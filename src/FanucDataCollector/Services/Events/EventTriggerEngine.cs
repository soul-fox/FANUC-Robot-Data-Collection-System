using FanucDataCollector.Data;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.Product;
using FanucDataCollector.Services.Session;
using FanucDataCollector.Services.TimeSeries;
using InfluxDB.Client;
using Microsoft.EntityFrameworkCore;
using Serilog.Context;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Events
{
    public class EventTriggerEngine
    {
        private readonly ChannelReader<object> _reader;
        private readonly ILogger<EventTriggerEngine> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly LogContextService _logContext;  // 新增
        private readonly HealthMetricsService _healthMetrics;

        //注入共享存储
        private readonly IActiveSessionStore _activeSessionStore;

        private CancellationTokenSource? _cts;

        // 缓存触发规则（Key = DeviceName_SignalName）
        private readonly ConcurrentDictionary<string, TriggerRule> _triggerRules = new();

        // 通过共享存储访问
        private ConcurrentDictionary<string, ProcessSession> _activeSessions => _activeSessionStore.ActiveSessions;

        // 记录每个触发信号的上一次值（用于判断上升沿）
        private readonly ConcurrentDictionary<string, bool> _lastTriggerValues = new();

        // 正在进行的 Recording Window（Key = deviceName + "_" + triggerSignalName）
        private readonly ConcurrentDictionary<string, RecordingWindow> _activeRecordingWindows = new();

        private readonly InfluxDB.Client.InfluxDBClient? _influxClient;

        private readonly InfluxDBOptions? _influxOptions;

       

        public EventTriggerEngine(
            IEventPublisher publisher,
            ILogger<EventTriggerEngine> logger,
            IServiceScopeFactory scopeFactory,
            LogContextService logContext,  // 新增
            HealthMetricsService healthMetrics,  // 新增
            IActiveSessionStore activeSessionStore,  // 新增
            InfluxDB.Client.InfluxDBClient? inflxClient = null,
            InfluxDBOptions? influxOptions = null)
        {
            _logger = logger;
            _scopeFactory = scopeFactory;
            _logContext = logContext;  // 新增
            _influxClient = inflxClient;
            _influxOptions = influxOptions;
            _healthMetrics = healthMetrics;
            _activeSessionStore = activeSessionStore;

            // 从接口获取 InMemoryEventPublisher 的 Reader
            if (publisher is InMemoryEventPublisher inMemoryPublisher)
            {
                _reader = inMemoryPublisher.Reader;
            }
            else
            {
                throw new InvalidOperationException("当前只支持 InMemoryEventPublisher 作为事件发布器");
            }
        }

        /// <summary>
        /// 启动事件监听（在 Program.cs 中调用）
        /// </summary>
        public async Task StartAsync(CancellationToken stoppingToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

            // 启动时从数据库加载触发规则
            await LoadTriggerRulesFromDatabaseAsync();

            // 服务启动时恢复之前未结束的会话
            await RecoverRunningSessionsAsync();

            // 启动事件监听任务
            _ = Task.Run(async () =>
            {
                _logger.LogInformation(LogEvents.ServiceStarted,
                    "EventTriggerEngine 已启动，开始监听信号变化事件...");

                await foreach (var @event in _reader.ReadAllAsync(_cts.Token))
                {
                    try
                    {
                        if (@event is SignalChangedEvent signalEvent)
                        {
                            await ProcessSignalChangedEventAsync(signalEvent);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(LogEvents.CriticalException, ex,
                            "处理信号变化事件时发生异常");
                    }
                }
            }, _cts.Token);

            // 启动定时任务，清理过期会话
            _ = Task.Run(async () => await CheckTimeoutSessionsAsync(_cts.Token), _cts.Token);
        }

        /// <summary>
        /// 热重载触发规则（配置 API 调用，无需重启服务）
        /// </summary>
        public Task ReloadRulesAsync()
        {
            return LoadTriggerRulesFromDatabaseAsync();
        }

        /// <summary>
        /// 从数据库加载启用的触发规则，并缓存到内存中（优化版：避免 N+1 查询）
        /// </summary>
        private async Task LoadTriggerRulesFromDatabaseAsync()
        {
            using var loadContext = _logContext.BeginOperation("LoadTriggerRules", "System", new Dictionary<string, object>
            {
                ["Component"] = "EventTriggerEngine"
            });

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                // ✅ 优化：一次性 Join 查询，避免 N+1
                var ruleDetails = await (
                    from rule in dbContext.TriggerRules
                    join signal in dbContext.SignalFanucConfigs on rule.SignalConfigId equals signal.Id
                    join device in dbContext.DeviceConfigs on signal.DeviceConfigId equals device.Id
                    where rule.EnableTrigger && rule.DeviceType.ToUpper() == "FANUC"
                    select new { rule, signal, device }
                ).ToListAsync();

                _triggerRules.Clear();

                int loadedCount = 0;

                foreach (var item in ruleDetails)
                {
                    var key = $"{item.device.DeviceName}_{item.signal.SignalName}";

                    var triggerRule = new TriggerRule
                    {
                        Id = item.rule.Id,
                        DeviceType = item.device.DeviceType,
                        DeviceName = item.device.DeviceName,
                        SignalConfigId = item.rule.SignalConfigId,
                        SignalName = item.signal.SignalName,
                        AddressType = item.signal.AddressType,
                        Address = item.signal.Address,
                        RulePurpose = item.rule.RulePurpose ?? "MainSession",
                        TriggerCondition = item.rule.TriggerCondition,
                        TriggerOperator = item.rule.TriggerOperator,
                        TriggerThreshold = item.rule.TriggerThreshold,
                        TriggerValue = item.rule.TriggerValue,
                        SessionTimeoutSeconds = item.rule.SessionTimeoutSeconds,
                        RecordSignals = item.rule.RecordSignals,
                        ProductAcquisitionStrategy = item.rule.ProductAcquisitionStrategy,
                        ParameterMapping = item.rule.ParameterMapping
                    };

                    _triggerRules[key] = triggerRule;
                    loadedCount++;
                }

                loadContext.Success(new Dictionary<string, object>
                {
                    ["RulesLoaded"] = loadedCount,
                    ["QueryOptimized"] = true
                });

                _logger.LogInformation(LogEvents.ConfigurationLoaded,
                    "触发规则加载完成（优化查询），共 {Count} 条", loadedCount);
            }
            catch (Exception ex)
            {
                loadContext.Failure(ex);
                _logger.LogError(LogEvents.CriticalException, ex, "加载触发规则时发生异常");
                throw;
            }
        }

        /// <summary>
        /// 服务启动时恢复之前未结束的会话
        /// </summary>
        private async Task RecoverRunningSessionsAsync()
        {
            using var recoveryContext = _logContext.BeginOperation("SessionRecovery", "System", new Dictionary<string, object>
            {
                ["Component"] = "EventTriggerEngine"
            });

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                var runningSessions = await dbContext.ProductionCycleSessions
                    .Where(s => s.Status == "Running")
                    .ToListAsync();

                int recoveredCount = 0;
                int timeoutCount = 0;

                foreach (var entity in runningSessions)
                {
                    // 检查是否已超时
                    var elapsedSeconds = (DateTime.UtcNow - entity.StartTime).TotalSeconds;

                    if (elapsedSeconds > entity.TimeoutSeconds)
                    {
                        // 已超时，更新为超时状态
                        entity.Status = "Timeout";
                        entity.EndTime = DateTime.UtcNow;
                        dbContext.Update(entity);
                        timeoutCount++;

                        _logger.LogWarning(LogEvents.SessionTimeout,
                            "会话恢复时检测到超时，SessionId={SessionId}, Device={Device}, 已运行 {Elapsed:F0}s",
                            entity.SessionId, entity.DeviceName, elapsedSeconds);

                        continue;
                    }

                    // 恢复到内存
                    var session = new ProcessSession
                    {
                        SessionId = entity.SessionId,
                        DeviceName = entity.DeviceName,
                        TriggerSignalName = entity.StartTriggerSignal ?? "",
                        StartTime = entity.StartTime,
                        ProductId = entity.ProductId  // 新增，恢复产品ID
                    };

                    _activeSessions[entity.SessionId] = session;

                    // 更新恢复次数
                    entity.RecoveryCount += 1;
                    entity.LastRecoveredTime = DateTime.UtcNow;
                    dbContext.Update(entity);

                    // ✅ 新增：恢复触发信号的上一次值，避免误判为上升沿
                    if (!string.IsNullOrEmpty(entity.StartTriggerSignal))
                    {
                        var triggerKey = $"{entity.DeviceName}_{entity.StartTriggerSignal}";
                        _lastTriggerValues[triggerKey] = true;
                        _logger.LogDebug("已恢复触发信号状态，Key={Key}, LastValue=true", triggerKey);
                    }

                    recoveredCount++;

                    _logger.LogInformation(
                        "【会话恢复】SessionId={SessionId}, Device={Device}, 恢复次数={Count}",
                        entity.SessionId, entity.DeviceName, entity.RecoveryCount);
                }



                // ==================== 处理未结束的 Recording Window ====================
                var runningWindows = await dbContext.EventSnapshots
                    .Where(e => e.SnapshotType == "RecordingWindow" && e.EndTimestamp == null)
                    .ToListAsync();

                int abandonedWindowCount = 0;

                foreach (var snapshot in runningWindows)
                {
                    // 检查是否超时（使用 24 小时作为默认超时）
                    var elapsedSeconds = (DateTime.UtcNow - snapshot.StartTimestamp).TotalSeconds;

                    // 标记为异常结束（因服务重启，无法归档历史数据）
                    snapshot.EndTimestamp = DateTime.UtcNow;
                    snapshot.DurationSeconds = (int)elapsedSeconds;
                    snapshot.SnapshotData = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Note = "服务重启，RecordingWindow 已自动关闭，未归档 InfluxDB 数据",
                        Reason = "ServiceRestart",
                        OriginalStartTime = snapshot.StartTimestamp,
                        AutoClosedAt = DateTime.UtcNow
                    });

                    dbContext.Update(snapshot);
                    abandonedWindowCount++;

                    _logger.LogWarning(
                        "【RecordingWindow 恢复】服务重启，自动关闭未结束的 RecordingWindow，SnapshotId={Id}, Device={Device}, Duration={Duration}s",
                        snapshot.Id, snapshot.DeviceType, elapsedSeconds);
                }

                if (abandonedWindowCount > 0)
                {
                    _logger.LogWarning("服务重启时发现 {Count} 个未结束的 Recording Window，已自动关闭", abandonedWindowCount);
                }



                await dbContext.SaveChangesAsync();

                recoveryContext.Success(new Dictionary<string, object>
                {
                    ["RecoveredSessions"] = recoveredCount,
                    ["TimeoutSessions"] = timeoutCount,
                    ["AbandonedWindows"] = abandonedWindowCount,
                    ["ActiveSessions"] = _activeSessions.Count
                });

                _logger.LogInformation("会话恢复完成，当前活跃会话数: {Count}（恢复: {Recovered}, 超时: {Timeout}）",
                    _activeSessions.Count, recoveredCount, timeoutCount);
            }
            catch (Exception ex)
            {
                recoveryContext.Failure(ex);
                _logger.LogError(LogEvents.CriticalException, ex, "会话恢复时发生异常");
                throw;
            }
        }

        /// <summary>
        /// 过程信号变化事件处理逻辑
        /// </summary>
        private async Task ProcessSignalChangedEventAsync(SignalChangedEvent signalEvent)
        {
            var key = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";

            if (!_triggerRules.TryGetValue(key, out var rule))
                return; // 该信号不是触发信号，直接忽略

            // ==================== 第一步：解析当前值 + 更新历史值 ====================

            // 获取上一次的布尔值（默认 false）
            bool lastBoolValue = _lastTriggerValues.GetOrAdd(key, false);

            // 尝试将当前值转换为布尔值
            bool currentBoolValue = false;
            bool isBoolSignal = true;

            try
            {
                currentBoolValue = Convert.ToBoolean(signalEvent.Value);
            }
            catch
            {
                // 非布尔型信号（如 R 寄存器浮点数）
                isBoolSignal = false;
            }

            // 更新历史值（仅布尔型信号才更新）
            if (isBoolSignal)
            {
                _lastTriggerValues[key] = currentBoolValue;
            }

            // ==================== 第二步：判断上升沿 / 下降沿 ====================

            bool isRisingEdge = isBoolSignal && !lastBoolValue && currentBoolValue;  // false → true
            bool isFallingEdge = isBoolSignal && lastBoolValue && !currentBoolValue;  // true → false

            // 数值型触发条件判断（仅用于启动，不用于关闭）
            bool numericTriggered = false;
            if (!isBoolSignal && signalEvent.Value != null)
            {
                numericTriggered = EvaluateTriggerCondition(rule, signalEvent.Value, lastBoolValue);
            }

            // ==================== 第三步：处理主会话（MainSession） ====================

            if (rule.RulePurpose == "MainSession")
            {
                // --- 3.1 启动条件 ---
                bool shouldStart = rule.TriggerCondition switch
                {
                    "RisingEdge" => isRisingEdge,
                    "FallingEdge" => isFallingEdge,
                    "ValueChanged" => isBoolSignal && (lastBoolValue != currentBoolValue),
                    _ => numericTriggered   // 数值型：GreaterThan / LessThan 等
                };

                if (shouldStart)
                {
                    // 检查该设备是否已有活跃会话
                    var existingSession = _activeSessions.Values
                        .FirstOrDefault(s => s.DeviceName == signalEvent.DeviceName);

                    if (existingSession == null)
                    {
                        // 尝试获取产品 ID
                        long? productId = null;
                        if (!string.IsNullOrEmpty(rule.ProductAcquisitionStrategy))
                        {
                            productId = await AcquireProductIdForMainSessionAsync(signalEvent.DeviceName, rule);
                        }

                        await CreateNewSessionAsync(signalEvent, rule, productId);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "设备 {Device} 已存在活跃会话 {SessionId}，跳过启动新会话",
                            signalEvent.DeviceName, existingSession.SessionId);
                    }
                }

                // --- 3.2 结束条件（固定为下降沿结束，与启动条件无关） ---
                // 规则：信号由 true 变回 false → 结束该信号对应的会话
                if (isFallingEdge)
                {
                    var sessionToEnd = _activeSessions.Values
                        .FirstOrDefault(s =>
                            s.DeviceName == signalEvent.DeviceName &&
                            s.TriggerSignalName == signalEvent.SignalName);

                    if (sessionToEnd != null)
                    {
                        _logger.LogInformation(
                            "【信号下降沿】Device={Device}, Signal={Signal}，准备结束会话 {SessionId}",
                            signalEvent.DeviceName, signalEvent.SignalName, sessionToEnd.SessionId);

                        await EndSession(sessionToEnd.SessionId, "SignalReturnedFalse");
                    }
                }
            }

            // ==================== 第四步：处理录制窗口（RecordingWindow） ====================

            if (rule.RulePurpose == "RecordingWindow")
            {
                var windowKey = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";

                _logger.LogDebug(
                    "【RecordingWindow 规则】Device={Device}, Signal={Signal}, 上升沿={Rising}, 下降沿={Falling}",
                    signalEvent.DeviceName, signalEvent.SignalName, isRisingEdge, isFallingEdge);

                // --- 4.1 启动条件 ---
                bool shouldStartWindow = rule.TriggerCondition switch
                {
                    "RisingEdge" => isRisingEdge,
                    "FallingEdge" => isFallingEdge,
                    "ValueChanged" => isBoolSignal && (lastBoolValue != currentBoolValue),
                    _ => numericTriggered
                };

                if (shouldStartWindow)
                {
                    if (!_activeRecordingWindows.ContainsKey(windowKey))
                    {
                        await StartRecordingWindowAsync(signalEvent, rule);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "设备 {Device} 的 Recording Window 已存在，跳过创建",
                            signalEvent.DeviceName);
                    }
                }

                // --- 4.2 结束条件（下降沿结束窗口） ---
                if (isFallingEdge)
                {
                    if (_activeRecordingWindows.TryGetValue(windowKey, out var window))
                    {
                        _logger.LogInformation(
                            "【信号下降沿】Device={Device}, Signal={Signal}，准备结束 RecordingWindow {SnapshotId}",
                            signalEvent.DeviceName, signalEvent.SignalName, window.SnapshotId);

                        await EndRecordingWindowAsync(window);
                    }
                }
            }
        }

        /// <summary>
        /// 创建新会话（同时写入数据库）
        /// 支持ProductID参数
        /// </summary>
        private async Task CreateNewSessionAsync(SignalChangedEvent signalEvent, TriggerRule rule, long? productId = null)
        {
            string sessionId = Guid.NewGuid().ToString("N");

            // ==================== 创建会话上下文 ====================
            using var sessionContext = _logContext.BeginOperation("SessionStart", signalEvent.DeviceName, new Dictionary<string, object>
            {
                ["SessionId"] = sessionId,
                ["TriggerSignal"] = signalEvent.SignalName,
                ["RulePurpose"] = rule.RulePurpose,
                ["TimeoutSeconds"] = rule.SessionTimeoutSeconds,
                ["ProductId"] = productId?.ToString() ?? "null"  // ✅ 新增日志
            });

            try
            {
                var session = new ProcessSession
                {
                    SessionId = sessionId,
                    DeviceName = signalEvent.DeviceName,
                    TriggerSignalName = signalEvent.SignalName,
                    StartTime = DateTime.UtcNow,
                    ProductId = productId //新增：保存产品ID到内存
                };

                // 现在写入的是共享字典
                _activeSessions[sessionId] = session;

                // 写入数据库
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                // 查询 device_config_id
                var deviceConfig = await dbContext.DeviceConfigs
                    .FirstOrDefaultAsync(d => d.DeviceName == signalEvent.DeviceName);

                var entity = new ProductionCycleSessionEntity
                {
                    SessionId = sessionId,
                    DeviceConfigId = deviceConfig?.Id ?? 0,
                    DeviceName = signalEvent.DeviceName,
                    StartTriggerType = "Signal",
                    StartTriggerSignal = signalEvent.SignalName,
                    StartTime = DateTime.UtcNow,
                    Status = "Running",
                    TimeoutSeconds = rule.SessionTimeoutSeconds,
                    Description = $"由信号 {signalEvent.SignalName} 触发",
                    ProductId = productId // 新增，保存到数据库
                };

                await dbContext.ProductionCycleSessions.AddAsync(entity);
                await dbContext.SaveChangesAsync();

                sessionContext.Success(new Dictionary<string, object>
                {
                    ["DatabaseId"] = entity.Id
                });

                _logger.LogInformation(LogEvents.SessionStarted,
                    "【会话启动】SessionId={SessionId}, Device={Device}, TriggerSignal={Signal}",
                    sessionId, signalEvent.DeviceName, signalEvent.SignalName, productId?.ToString() ?? "未绑定");

                UpdateHealthSessionStats(signalEvent.DeviceName);  // ✅ 新增
            }
            catch (Exception ex)
            {
                sessionContext.Failure(ex);
                _logger.LogError(LogEvents.CriticalException, ex,
                    "创建会话失败，SessionId={SessionId}, Device={Device}",
                    sessionId, signalEvent.DeviceName);
                throw;
            }
        }

        /// <summary>
        /// 过程记录会话信息
        /// </summary>
        public class ProcessSession
        {
            public string SessionId { get; set; } = string.Empty;
            public string DeviceName { get; set; } = string.Empty;
            public string TriggerSignalName { get; set; } = string.Empty;
            public DateTime StartTime { get; set; }

            // ✅ 线程安全的 ProductId 读写
            private long? _productId;
            private readonly object _productIdLock = new object();

            public long? ProductId
            {
                get
                {
                    lock (_productIdLock)
                    {
                        return _productId;
                    }
                }
                set
                {
                    lock (_productIdLock)
                    {
                        _productId = value;
                    }
                }
            }
        }

        /// <summary>
        /// 正在进行的 Recording Window（内存中）
        /// </summary>
        public class RecordingWindow
        {
            public long SnapshotId { get; set; }
            public string SessionId { get; set; } = string.Empty;
            public string DeviceName { get; set; } = string.Empty;
            public string TriggerSignalName { get; set; } = string.Empty;
            public DateTime StartTime { get; set; }
            public List<long> RecordSignalConfigIds { get; set; } = new();

            //新增，支持直接绑定产品
            public long? ProductId { get; set; }
        }

        /// <summary>
        /// 定期检查超时会话
        /// </summary>
        private async Task CheckTimeoutSessionsAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var now = DateTime.UtcNow;
                    int checkedCount = 0;
                    int timeoutCount = 0;

                    foreach (var session in _activeSessions.Values.ToList())
                    {
                        checkedCount++;
                        var ruleKey = $"{session.DeviceName}_{session.TriggerSignalName}";

                        if (_triggerRules.TryGetValue(ruleKey, out var rule))
                        {
                            var elapsedSeconds = (now - session.StartTime).TotalSeconds;

                            if (elapsedSeconds > rule.SessionTimeoutSeconds)
                            {
                                timeoutCount++;
                                await EndSession(session.SessionId, "Timeout");
                            }
                        }
                    }

                    if (timeoutCount > 0)
                    {
                        _logger.LogWarning("会话超时检查完成，检查 {Checked} 个会话，发现 {Timeout} 个超时",
                            checkedCount, timeoutCount);
                    }


                    // ==================== 检查 Recording Window 超时 ====================
                    int windowCheckedCount = 0;
                    int windowTimeoutCount = 0;

                    foreach (var window in _activeRecordingWindows.Values.ToList())
                    {
                        windowCheckedCount++;
                        var ruleKey = $"{window.DeviceName}_{window.TriggerSignalName}";

                        if (_triggerRules.TryGetValue(ruleKey, out var rule))
                        {
                            var elapsedSeconds = (now - window.StartTime).TotalSeconds;

                            // 使用规则配置的超时时间，默认 24 小时
                            var timeoutSeconds = rule.SessionTimeoutSeconds > 0
                                ? rule.SessionTimeoutSeconds
                                : 86400;

                            if (elapsedSeconds > timeoutSeconds)
                            {
                                windowTimeoutCount++;
                                _logger.LogWarning(LogEvents.SessionTimeout,
                                    "Recording Window 超时，SnapshotId={Id}, Device={Device}, Duration={Duration:F0}s, Timeout={Timeout}s",
                                    window.SnapshotId, window.DeviceName, elapsedSeconds, timeoutSeconds);

                                await EndRecordingWindowAsync(window);
                            }
                        }
                    }

                    if (windowTimeoutCount > 0)
                    {
                        _logger.LogWarning("Recording Window 超时检查完成，检查 {Checked} 个窗口，发现 {Timeout} 个超时",
                            windowCheckedCount, windowTimeoutCount);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(LogEvents.CriticalException, ex, "检查超时会话时发生异常");
                }

                await Task.Delay(5000, cancellationToken);
            }
        }

        /// <summary>
        /// 开始 Recording Window（支持独立启动，不再强制依赖 MainSession）
        /// </summary>
        private async Task StartRecordingWindowAsync(SignalChangedEvent signalEvent, TriggerRule rule, long? productId = null)
        {
            using var windowContext = _logContext.BeginOperation("RecordingWindowStart", signalEvent.DeviceName, new Dictionary<string, object>
            {
                ["TriggerSignal"] = signalEvent.SignalName,
                ["RulePurpose"] = rule.RulePurpose
            });

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                // 添加产品绑定服务，用于获取当前设备产品的ID（如果有的话），以便在创建 Recording Window 时关联产品
                var bindingService = scope.ServiceProvider.GetRequiredService<IProductBindingService>();

                // 查询当前是否有活跃主会话（可选关联）
                var activeSession = _activeSessions.Values
            .FirstOrDefault(s => s.DeviceName.Equals(signalEvent.DeviceName, StringComparison.OrdinalIgnoreCase));

                string sessionId = activeSession?.SessionId ?? string.Empty;

                // ==================== 产品绑定策略（修复版） ====================
                string productSource = "未绑定";

                // ✅ 策略1：配置了产品获取策略 → 读机器人参数查询产品
                if (!string.IsNullOrEmpty(rule.ProductAcquisitionStrategy)
                    && !string.IsNullOrEmpty(rule.ParameterMapping))
                {
                    _logger.LogInformation(
                        "【RecordingWindow-策略1】检测到产品获取策略，开始从机器人读取参数，Device={Device}",
                        signalEvent.DeviceName);

                    productId = await AcquireProductFromParametersAsync(
                        signalEvent.DeviceName,
                        rule,
                        scope);

                    if (productId.HasValue)
                    {
                        productSource = "机器人参数匹配";

                        // 成功获取产品后，若主会话存在且未绑定产品，则回写
                        if (activeSession != null && !activeSession.ProductId.HasValue)
                        {
                            await bindingService.BindProductToSessionAsync(
                                activeSession.SessionId,
                                productId.Value,
                                source: "RecordingWindowTriggered");

                            _logger.LogInformation(
                                "【RecordingWindow 回写主会话】SessionId={SessionId}, ProductId={ProductId}",
                                activeSession.SessionId, productId.Value);
                        }
                    }
                    else
                    {
                        _logger.LogWarning(
                            "【RecordingWindow-策略1-未匹配】未找到匹配产品，Device={Device}",
                            signalEvent.DeviceName);
                    }
                }
                // ✅ 策略2：未配置策略但有主会话 → 直接继承主会话产品（不进入获取方法）
                else if (activeSession != null)
                {
                    if (activeSession.ProductId.HasValue)
                    {
                        productId = activeSession.ProductId;
                        productSource = "继承主会话";

                        _logger.LogInformation(
                            "【RecordingWindow-策略2-继承】从主会话继承产品，" +
                            "SessionId={SessionId}, ProductId={ProductId}",
                            activeSession.SessionId, productId.Value);
                    }
                    else
                    {
                        productSource = "主会话未绑定产品";

                        _logger.LogDebug(
                            "【RecordingWindow-策略2-跳过】主会话未绑定产品，RecordingWindow 不绑定产品");
                    }
                }
                // ✅ 策略3：无策略且无主会话 → 不绑定产品
                else
                {
                    productSource = "无策略无主会话";

                    _logger.LogDebug(
                        "【RecordingWindow-策略3-跳过】无主会话且未配置产品获取策略，" +
                        "RecordingWindow 不绑定产品");
                }

                // 在 event_snapshots 表中创建一条 Recording Window 记录
                var entity = new EventSnapshotEntity
                {
                    SessionId = sessionId,
                    DeviceType = rule.DeviceType ?? "Unknown",
                    SignalConfigId = rule.SignalConfigId,
                    SnapshotType = "RecordingWindow",
                    EventType = "ProcessRecording",
                    TriggerSignalName = signalEvent.SignalName,
                    StartTimestamp = DateTime.UtcNow,
                    Description = $"Recording Window triggered by {signalEvent.SignalName}",
                    ProductId = productId //新增产品支持
                };

                await dbContext.EventSnapshots.AddAsync(entity);
                await dbContext.SaveChangesAsync();

                // 创建内存中的 Recording Window
                var window = new RecordingWindow
                {
                    SnapshotId = entity.Id,
                    SessionId = sessionId,
                    DeviceName = signalEvent.DeviceName,
                    TriggerSignalName = signalEvent.SignalName,
                    StartTime = DateTime.UtcNow,
                    ProductId = productId //保存到内存
                };

                // 解析 record_signals
                if (!string.IsNullOrWhiteSpace(rule.RecordSignals))
                {
                    try
                    {
                        window.RecordSignalConfigIds = System.Text.Json.JsonSerializer.Deserialize<List<long>>(rule.RecordSignals) ?? new List<long>();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning("解析 RecordSignals 失败，SnapshotId={SnapshotId}, RecordSignals={RecordSignals}, Error={Error}",
                            entity.Id, rule.RecordSignals, ex.Message);
                    }
                }

                var windowKey = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";
                _activeRecordingWindows[windowKey] = window;

                windowContext.Success(new Dictionary<string, object>
                {
                    ["SnapshotId"] = entity.Id,
                    ["AssociatedSessionId"] = sessionId,
                    ["RecordSignalCount"] = window.RecordSignalConfigIds.Count,
                    ["ProductId"] = productId?.ToString() ?? "null",  // ✅ 新增日志
                    ["ProductSource"] = productSource
                });

                // ✅ 优化后的日志输出
                _logger.LogInformation(LogEvents.RecordingWindowStarted,
                    "【Recording Window 开始】SnapshotId={SnapshotId}, Device={Device}, TriggerSignal={Signal}, " +
                    "AssociatedSession={SessionId}, ProductId={ProductId}, ProductSource={Source}, RecordSignals={Count}",
                    entity.Id,
                    signalEvent.DeviceName,
                    signalEvent.SignalName,
                    sessionId == "" ? "无主会话" : sessionId,
                    productId?.ToString() ?? "未绑定",
                    productSource,
                    window.RecordSignalConfigIds.Count);

                UpdateHealthSessionStats(signalEvent.DeviceName);  // ✅ 新增
            }
            catch (Exception ex)
            {
                windowContext.Failure(ex);
                _logger.LogError(LogEvents.CriticalException, ex,
                    "启动 Recording Window 失败，Device={Device}, Signal={Signal}",
                    signalEvent.DeviceName, signalEvent.SignalName);
                throw;
            }
        }

        /// <summary>
        /// 结束 Recording Window（完整版本：从 InfluxDB 查询数据并归档到 MySQL）
        /// </summary>
        private async Task EndRecordingWindowAsync(RecordingWindow window)
        {
            using var windowContext = _logContext.BeginOperation("RecordingWindowEnd", window.DeviceName, new Dictionary<string, object>
            {
                ["SnapshotId"] = window.SnapshotId,
                ["TriggerSignal"] = window.TriggerSignalName
            });

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                var entity = await dbContext.EventSnapshots
                    .FirstOrDefaultAsync(e => e.Id == window.SnapshotId);

                if (entity == null)
                {
                    _logger.LogWarning("未找到对应的 EventSnapshot 记录，SnapshotId={SnapshotId}", window.SnapshotId);
                    return;
                }

                DateTime endTime = DateTime.UtcNow;
                entity.EndTimestamp = endTime;
                entity.DurationSeconds = (int)(endTime - entity.StartTimestamp).TotalSeconds;

                List<object> dataPoints = new();

                if (_influxClient == null)
                {
                    _logger.LogWarning("InfluxDBClient 未注入，无法查询真实数据，仅记录基本信息");
                    entity.SnapshotData = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        SnapshotId = window.SnapshotId,
                        DeviceName = window.DeviceName,
                        TriggerSignal = window.TriggerSignalName,
                        StartTime = window.StartTime,
                        EndTime = endTime,
                        DurationSeconds = entity.DurationSeconds,
                        Note = "InfluxDBClient 未注入，仅记录基本信息"
                    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

                    dbContext.Update(entity);
                    await dbContext.SaveChangesAsync();
                    return;
                }

                try
                {
                    // 执行 Flux 查询
                    var queryApi = _influxClient.GetQueryApi();

                    var startTimeUtc = window.StartTime.Kind == DateTimeKind.Utc
    ? window.StartTime
    : window.StartTime.ToUniversalTime();

                    var endTimeUtc = endTime.Kind == DateTimeKind.Utc
                        ? endTime
                        : endTime.ToUniversalTime();

                    var fluxQuery = $@"
from(bucket: ""robot_data"")
  |> range(start: {startTimeUtc:yyyy-MM-ddTHH:mm:ss.fffZ}, stop: {endTimeUtc:yyyy-MM-ddTHH:mm:ss.fffZ})
  |> filter(fn: (r) => r._measurement == ""robot_signal"")
  |> filter(fn: (r) => r.snapshot_id == ""{window.SnapshotId}"")
  |> keep(columns: [""_time"", ""device_name"", ""signal_name"", ""address_type"", ""_value"", ""is_alarm""])
  |> sort(columns: [""_time""])
";

                    _logger.LogDebug("【Flux 查询】SnapshotId={Id}, StartTime={Start}, EndTime={End}",
                        window.SnapshotId, startTimeUtc, endTimeUtc);

                    var org = _influxOptions?.Organization ?? "fanuc";
                    var tables = await queryApi.QueryAsync(fluxQuery, org);

                    foreach (var table in tables)
                    {
                        foreach (var record in table.Records)
                        {
                            dataPoints.Add(new
                            {
                                Time = record.GetTime()?.ToDateTimeUtc().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),   // ← 核心修复
                                SignalName = record.GetValueByKey("signal_name")?.ToString(),
                                AddressType = record.GetValueByKey("address_type")?.ToString(),
                                Value = record.GetValue(),
                                IsAlarm = string.Equals(record.GetValueByKey("is_alarm")?.ToString(), "true", StringComparison.OrdinalIgnoreCase)
                            });
                        }
                    }

                    var snapshotData = new
                    {
                        SnapshotId = window.SnapshotId,
                        DeviceName = window.DeviceName,
                        TriggerSignal = window.TriggerSignalName,
                        StartTime = window.StartTime,
                        EndTime = endTime,
                        DurationSeconds = entity.DurationSeconds,
                        DataPointCount = dataPoints.Count,
                        DataPoints = dataPoints
                    };

                    entity.SnapshotData = System.Text.Json.JsonSerializer.Serialize(snapshotData, new System.Text.Json.JsonSerializerOptions
                    {
                        WriteIndented = true
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(LogEvents.CriticalException, ex,
                        "从 InfluxDB 查询 Recording Window 数据时发生异常，SnapshotId={SnapshotId}", window.SnapshotId);

                    entity.SnapshotData = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Error = ex.Message,
                        Note = "查询失败，仅记录结束信息"
                    });
                }

                dbContext.Update(entity);
                await dbContext.SaveChangesAsync();

                // 从内存中移除
                var windowKey = $"{window.DeviceName}_{window.TriggerSignalName}";
                _activeRecordingWindows.TryRemove(windowKey, out _);

                windowContext.Success(new Dictionary<string, object>
                {
                    ["DurationSeconds"] = entity.DurationSeconds ?? 0,
                    ["DataPointCount"] = dataPoints.Count
                });

                _logger.LogInformation(LogEvents.RecordingWindowEnded,
    "【Recording Window 结束并归档】SnapshotId={SnapshotId}, Device={Device}, " +
    "Duration={Duration}s, ProductId={ProductId}, DataPoints={Count}",
    window.SnapshotId, window.DeviceName, entity.DurationSeconds,
    window.ProductId?.ToString() ?? "未绑定",
    dataPoints.Count);

                UpdateHealthSessionStats(window.DeviceName);  // ✅ 新增
            }
            catch (Exception ex)
            {
                windowContext.Failure(ex);
                _logger.LogError(LogEvents.CriticalException, ex,
                    "结束 Recording Window 时发生异常，SnapshotId={SnapshotId}",
                    window.SnapshotId);
                throw;
            }
        }

        /// <summary>
        /// 结束会话
        /// </summary>
        private async Task EndSession(string sessionId, string reason)
        {
            if (_activeSessions.TryRemove(sessionId, out var session))
            {
                var duration = (DateTime.UtcNow - session.StartTime).TotalSeconds;

                using var endContext = _logContext.BeginOperation("SessionEnd", session.DeviceName, new Dictionary<string, object>
                {
                    ["SessionId"] = sessionId,
                    ["Reason"] = reason,
                    ["DurationSeconds"] = duration
                });

                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                    var entity = await dbContext.ProductionCycleSessions
                        .FirstOrDefaultAsync(s => s.SessionId == sessionId);

                    if (entity != null)
                    {
                        entity.EndTime = DateTime.UtcNow;
                        entity.Status = reason == "Timeout" ? "Timeout" : "Finished";
                        dbContext.Update(entity);
                        await dbContext.SaveChangesAsync();
                    }

                    endContext.Success();

                    _logger.LogInformation(LogEvents.SessionEnded,
     "【会话结束】SessionId={SessionId}, Device={Device}, TriggerSignal={Signal}, " +
     "Duration={Duration:F1}s, Reason={Reason}, ProductId={ProductId}",
     sessionId, session.DeviceName, session.TriggerSignalName, duration, reason,
     session.ProductId?.ToString() ?? "未绑定");

                    UpdateHealthSessionStats(session.DeviceName);  // ✅ 新增
                }
                catch (Exception ex)
                {
                    endContext.Failure(ex);
                    _logger.LogError(LogEvents.CriticalException, ex,
                        "结束会话时发生异常，SessionId={SessionId}",
                        sessionId);
                    throw;
                }
            }
        }

        /// <summary>
        /// 获取指定设备当前活跃的会话（如果有多个，返回第一个）
        /// </summary>
        public ProcessSession? GetActiveSession(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName))
                return null;

            return _activeSessions.Values
                .FirstOrDefault(s => s.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 获取指定设备当前所有正在进行的 Recording Window（支持一个设备多个并行窗口）
        /// </summary>
        public List<RecordingWindow> GetActiveRecordingWindows(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName))
                return new List<RecordingWindow>();

            return _activeRecordingWindows.Values
                .Where(w => w.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // ✅ 新增：统一更新会话统计到健康指标
        // 避免在4个地方重复写相同的统计逻辑
        private void UpdateHealthSessionStats(string deviceName)
        {
            int activeSessions = _activeSessions.Values
                .Count(s => s.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));

            int activeWindows = _activeRecordingWindows.Values
                .Count(w => w.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));

            // 注入 HealthMetricsService 后调用（见第二步）
            _healthMetrics.UpdateSessionStats(deviceName, activeSessions, activeWindows);
        }

        public void Stop()
        {
            _cts?.Cancel();
            _logger.LogInformation(LogEvents.ServiceStopping, "EventTriggerEngine 已停止");
        }



        // ==================== 新增：产品获取相关方法 ====================

        /// <summary>
        /// 根据策略获取产品ID（场景2：主会话启动时）
        /// </summary>
        private async Task<long?> AcquireProductIdForMainSessionAsync(string deviceName, TriggerRule rule)
        {
            // ✅ 调试日志 1
            _logger.LogInformation("【调试-Step1】进入 AcquireProductIdForMainSessionAsync，Device={Device}", deviceName);

            if (string.IsNullOrEmpty(rule.ProductAcquisitionStrategy))
            {
                //✅ 调试日志1.5
                _logger.LogWarning("【调试-Step2】ProductAcquisitionStrategy 为空");
                return null;
            }

            try
            {
                // ✅ 调试日志 2：输出原始 JSON
                _logger.LogInformation("【调试-Step3】原始 JSON: {Json}", rule.ProductAcquisitionStrategy);

                // ✅ 关键：使用不区分大小写的反序列化选项
                var options = new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true  // ← 忽略大小写
                };

                var strategyConfig = System.Text.Json.JsonSerializer.Deserialize<ProductAcquisitionConfig>(rule.ProductAcquisitionStrategy);
                if (strategyConfig == null)
                {
                    // ✅ 调试日志2.1：反序列化结果为 null
                    _logger.LogWarning("【调试-Step4】JSON 反序列化结果为 null");
                    return null;
                }

                // ✅ 调试日志 3：输出解析后的字段
                _logger.LogInformation("【调试-Step5】解析成功 - Type={Type}, ProductTypeId={ProductTypeId}, MatchStrategy={MatchStrategy}, OnNotFound={OnNotFound}",
                    strategyConfig.Type ?? "null",
                    strategyConfig.ProductTypeId,
                    strategyConfig.MatchStrategy ?? "null",
                    strategyConfig.OnNotFound ?? "null");

                // ✅ 调试日志 4：输出大写后的结果
                var typeUpper = strategyConfig.Type?.ToUpper();
                _logger.LogInformation("【调试-Step6】Type.ToUpper()={TypeUpper}", typeUpper ?? "null");


                using var scope = _scopeFactory.CreateScope();
                var productService = scope.ServiceProvider.GetRequiredService<IProductManagementService>();

                // 根据策略类型处理
                switch (strategyConfig.Type?.ToUpper())
                {
                    case "READFROMPLC":
                    case "READFROMROBOT":
                        // 从机器人/PLC 读取参数
                        _logger.LogInformation("【调试-Step7】匹配到 ReadFromRobot 策略，开始读取参数");
                        return await AcquireProductFromParametersAsync(deviceName, rule, scope);

                    case "INHERITFROMMESSYSTEM":
                        // 从 MES 系统继承（预留接口）
                        _logger.LogWarning("MES 系统集成尚未实现");
                        return null;

                    default:
                        _logger.LogWarning("【调试-Step8-ERROR】未知的产品获取策略: Type={Type}, TypeUpper={TypeUpper}",
                    strategyConfig.Type ?? "null", typeUpper ?? "null");
                        _logger.LogWarning("未知的产品获取策略: {Type}", strategyConfig.Type);
                        return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取产品ID失败，Device={Device}", deviceName);
                _logger.LogError(ex, "【调试-Step10-ERROR】获取产品ID失败，Device={Device}", deviceName);
                return null;
            }
        }

        /// <summary>
        /// 从机器人参数动态创建产品（场景3：RecordingWindow 触发时）
        /// </summary>
        private async Task<long?> AcquireProductFromParametersAsync(string deviceName, TriggerRule rule, IServiceScope existingScope)
        {
            try
            {
                // ✅ 防护1：未配置策略
                if (string.IsNullOrEmpty(rule.ProductAcquisitionStrategy))
                {
                    _logger.LogDebug(
                "【产品获取跳过】未配置产品获取策略，Device={Device}", deviceName);
                    return null;
                }

                // ✅ 防护2：未配置参数映射
                if (string.IsNullOrEmpty(rule.ParameterMapping))
                {
                    _logger.LogDebug(
                        "【产品获取跳过】未配置参数映射，Device={Device}", deviceName);
                    return null;
                }

                // ✅ 替换为（复用传入的 scope）：
                var productService = existingScope.ServiceProvider.GetRequiredService<IProductManagementService>();
                var dbContext = existingScope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
                var robotManager = existingScope.ServiceProvider.GetRequiredService<FanucRobotManager>();

                // 解析策略配置
                var strategy = System.Text.Json.JsonSerializer.Deserialize<ProductAcquisitionConfig>(rule.ProductAcquisitionStrategy,new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (strategy == null || strategy.ProductTypeId == 0)
                {
                    _logger.LogDebug("【产品获取跳过】策略配置解析失败或未指定 ProductTypeId，Device={Device}", deviceName);
                    return null;
                }

                // 解析参数映射
                var parameterMappings = System.Text.Json.JsonSerializer.Deserialize<List<ParameterMapping>>(rule.ParameterMapping, new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive = true });
                if (parameterMappings == null || !parameterMappings.Any())
                {
                    _logger.LogDebug(
                "【产品获取跳过】参数映射列表为空，Device={Device}", deviceName);
                    return null;
                }

                // ✅ 关键：从机器人读取参数
                var attributes = new Dictionary<string, string>();

                // 获取设备的通信对象
                var communication = robotManager.Get(deviceName);
                if (communication == null || !communication.IsConnected)
                {
                    _logger.LogWarning("设备未连接，无法读取参数，Device={Device}", deviceName);
                    return null;
                }

                foreach (var mapping in parameterMappings)
                {
                    // 从数据库查询信号配置
                    var signalConfig = await dbContext.SignalFanucConfigs
                        .FirstOrDefaultAsync(s => s.Id == mapping.SignalConfigId);

                    if (signalConfig == null)
                    {
                        _logger.LogWarning("信号配置不存在，SignalConfigId={Id}", mapping.SignalConfigId);
                        continue;
                    }

                    // 根据地址类型读取值
                    object? value = null;
                    try
                    {
                        switch (signalConfig.AddressType?.ToUpper())
                        {
                            case "R":
                                value = await communication.ReadRAsync(signalConfig.Address);
                                break;
                            case "GI":
                                value = await communication.ReadGIAsync(signalConfig.Address);
                                break;
                            case "GO":
                                value = await communication.ReadGOAsync(signalConfig.Address);
                                break;
                            case "DI":
                                value = await communication.ReadDIAsync(signalConfig.Address);
                                break;
                            case "DO":
                                value = await communication.ReadDOAsync(signalConfig.Address);
                                break;
                            default:
                                _logger.LogWarning("不支持的地址类型: {Type}", signalConfig.AddressType);
                                continue;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "读取信号失败，SignalName={Name}, Address={Address}",
                            signalConfig.SignalName, signalConfig.Address);
                        continue;
                    }

                    if (value != null)
                    {
                        // 转换为字符串（整数转换时去掉小数点）
                        string strValue = value is double d ? ((int)d).ToString() : value.ToString() ?? "";
                        attributes[mapping.AttributeKey] = strValue;
                    }
                }

                if (!attributes.Any())
                {
                    _logger.LogWarning("未能读取到任何参数，无法创建产品");
                    return null;
                }

                // ✅ 核心改变：查询产品而非创建
                var product = await productService.FindSingleByAttributesAsync(
                    attributes,
                    productTypeId: strategy.ProductTypeId,
                    matchStrategy: strategy.MatchStrategy ?? "Latest");

                if (product == null)
                {
                    // 根据策略处理未找到的情况
                    switch (strategy.OnNotFound?.ToUpper())
                    {
                        case "ERROR":
                            _logger.LogError("【产品查询失败】未找到匹配的产品，Device={Device}, 查询条件={Criteria}",
                                deviceName, System.Text.Json.JsonSerializer.Serialize(attributes));
                            return null;

                        case "CREATEPLACEHOLDER":
                            // 创建占位产品（状态标记为 "待补录"）
                            _logger.LogWarning("【产品查询失败】未找到匹配产品，创建占位产品");
                            var placeholder = await productService.CreateProductAsync(
                                strategy.ProductTypeId,
                                $"PLACEHOLDER-{DateTime.Now:yyyyMMddHHmmss}",
                                attributes);
                            await productService.UpdateStatusAsync(placeholder.Id, "Pending");
                            return placeholder.Id;

                        case "IGNORE":
                        default:
                            _logger.LogWarning("【产品查询失败】未找到匹配产品，忽略并继续，Device={Device}",
                                deviceName);
                            return null;
                    }
                }

                _logger.LogInformation(
                    "【产品查询成功】Device={Device}, ProductId={ProductId}, ProductCode={ProductCode}, 查询条件={attributes}",
                    deviceName, product.Id, product.ProductCode, System.Text.Json.JsonSerializer.Serialize(attributes));

                return product.Id;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "从参数创建产品失败，Device={Device}", deviceName);
                return null;
            }
        }

        /// <summary>
        /// 生成产品编码（根据业务规则）
        /// </summary>
        private string GenerateProductCode(Dictionary<string, string> attributes, ProductAcquisitionConfig strategy)
        {
            // 如果配置了模板，使用模板生成
            if (!string.IsNullOrEmpty(strategy.CodeTemplate))
            {
                string code = strategy.CodeTemplate;
                foreach (var kvp in attributes)
                {
                    code = code.Replace($"{{{kvp.Key}}}", kvp.Value);
                }
                return code;
            }

            // 示例：批号-型号-焊缝号
            if (attributes.TryGetValue("batch_no", out var batchNo) &&
                attributes.TryGetValue("model", out var model) &&
                attributes.TryGetValue("weld_seam_no", out var weldSeamNo))
            {
                return $"{batchNo}-{model}-{weldSeamNo}";
            }

            // 兜底：使用时间戳
            return $"AUTO-{DateTime.Now:yyyyMMddHHmmss}";
        }

        // ==================== 辅助类定义 ====================

        /// <summary>
        /// 产品获取策略配置（扩展版）
        /// </summary>
        private class ProductAcquisitionConfig
        {
            [System.Text.Json.Serialization.JsonPropertyName("type")]
            public string Type { get; set; } = string.Empty;  // ReadFromRobot / ReadFromPLC / InheritFromMainSession

            [System.Text.Json.Serialization.JsonPropertyName("productTypeId")]


            public long ProductTypeId { get; set; }

            [System.Text.Json.Serialization.JsonPropertyName("matchStrategy")]
            // ✅ 新增：匹配策略
            public string? MatchStrategy { get; set; }  // First / Latest / Error（默认 Latest）

            // ✅ 新增：未找到时的处理策略
            [System.Text.Json.Serialization.JsonPropertyName("onNotFound")]
            public string? OnNotFound { get; set; }  // Error / CreatePlaceholder / Ignore（默认 Ignore）

            // 保留字段（可选，用于创建占位产品时）
            [System.Text.Json.Serialization.JsonPropertyName("codeTemplate")]
            public string? CodeTemplate { get; set; }
        }

        /// <summary>
        /// 参数映射配置
        /// </summary>
        private class ParameterMapping
        {
            [System.Text.Json.Serialization.JsonPropertyName("attributeKey")]
            public string AttributeKey { get; set; } = string.Empty;  // 如 "batch_no"

            [System.Text.Json.Serialization.JsonPropertyName("signalConfigId")]
            public long SignalConfigId { get; set; }                  // 对应 signal_fanucconfigs.id
        }



        /// <summary>
        /// 评估触发条件（支持布尔型和数值型）
        /// </summary>
        /// <param name="rule">触发规则</param>
        /// <param name="currentValue">当前信号值</param>
        /// <param name="lastBoolValue">上一次的布尔值（用于上升沿/下降沿判断）</param>
        /// <returns>是否满足触发条件</returns>
        private bool EvaluateTriggerCondition(TriggerRule rule, object? currentValue, bool lastBoolValue)
        {
            if (currentValue == null) return false;

            // ==================== 数值型触发（GreaterThan / LessThan / Equals / Between） ====================
            if (rule.TriggerOperator != null && double.TryParse(currentValue?.ToString(), out double numericValue))
            {
                _logger.LogDebug("【触发评估-数值型】Signal={Signal}, Operator={Operator}, Value={Value}, Threshold={Threshold}",
                    rule.SignalName, rule.TriggerOperator, numericValue, rule.TriggerThreshold);

                switch (rule.TriggerOperator.ToUpper())
                {
                    case "GREATERTHAN":
                        if (double.TryParse(rule.TriggerThreshold, out var gtThreshold))
                        {
                            return numericValue > gtThreshold;
                        }
                        break;

                    case "LESSTHAN":
                        if (double.TryParse(rule.TriggerThreshold, out var ltThreshold))
                        {
                            return numericValue < ltThreshold;
                        }
                        break;

                    case "EQUALS":
                        if (double.TryParse(rule.TriggerValue, out var eqValue))
                        {
                            return Math.Abs(numericValue - eqValue) < 0.0001; // 浮点数比较容差
                        }
                        break;

                    case "BETWEEN":
                        // TriggerThreshold 格式：min,max
                        if (!string.IsNullOrEmpty(rule.TriggerThreshold))
                        {
                            var parts = rule.TriggerThreshold.Split(',');
                            if (parts.Length == 2 &&
                                double.TryParse(parts[0], out var min) &&
                                double.TryParse(parts[1], out var max))
                            {
                                return numericValue >= min && numericValue <= max;
                            }
                        }
                        break;
                }

                _logger.LogWarning("数值型触发条件配置错误，Operator={Operator}, Threshold={Threshold}",
                    rule.TriggerOperator, rule.TriggerThreshold);
                return false;
            }

            // ==================== 布尔型触发（RisingEdge / FallingEdge / ValueChanged） ====================
            bool currentBool;
            try
            {
                currentBool = Convert.ToBoolean(currentValue);
            }
            catch
            {
                _logger.LogWarning("无法将值转换为布尔型，Value={Value}", currentValue);
                return false;
            }

            _logger.LogDebug("【触发评估-布尔型】Signal={Signal}, Condition={Condition}, LastValue={Last}, CurrentValue={Current}",
                rule.SignalName, rule.TriggerCondition, lastBoolValue, currentBool);

            return rule.TriggerCondition switch
            {
                "RisingEdge" => !lastBoolValue && currentBool,
                "FallingEdge" => lastBoolValue && !currentBool,
                "ValueChanged" => lastBoolValue != currentBool,
                _ => false
            };
        }












        public async Task StopAsync()
        {
            _logger.LogInformation(LogEvents.ServiceStopping, "EventTriggerEngine 正在停止...");

            try
            {
                _cts?.Cancel();

                // ==================== 步骤 1：先结束所有 Recording Window（数据归档优先） ====================
                _logger.LogInformation("【停止步骤 1/2】正在结束 {Count} 个 Recording Window...", _activeRecordingWindows.Count);

                var endWindowTasks = _activeRecordingWindows.Values
                    .Select(w => EndRecordingWindowAsync(w))
                    .ToList();

                if (endWindowTasks.Any())
                {
                    var allWindowsTask = Task.WhenAll(endWindowTasks);
                    var timeoutTask = Task.Delay(TimeSpan.FromSeconds(8)); // 增加超时时间到 8 秒

                    var completedTask = await Task.WhenAny(allWindowsTask, timeoutTask);

                    if (completedTask == allWindowsTask)
                    {
                        _logger.LogInformation("✅ 所有 Recording Window 已正常归档");
                    }
                    else
                    {
                        _logger.LogWarning("⚠️  部分 Recording Window 未在 8 秒内归档完成");
                    }
                }

                // ==================== 步骤 2：再结束所有主会话 ====================
                _logger.LogInformation("【停止步骤 2/2】正在结束 {Count} 个活跃会话...", _activeSessions.Count);

                var endSessionTasks = _activeSessions.Values
                    .Select(s => EndSession(s.SessionId, "ServiceStopping"))
                    .ToList();

                if (endSessionTasks.Any())
                {
                    var allSessionsTask = Task.WhenAll(endSessionTasks);
                    var timeoutTask = Task.Delay(TimeSpan.FromSeconds(5));

                    var completedTask = await Task.WhenAny(allSessionsTask, timeoutTask);

                    if (completedTask == allSessionsTask)
                    {
                        _logger.LogInformation("✅ 所有活跃会话已正常结束");
                    }
                    else
                    {
                        _logger.LogWarning("⚠️  部分会话未在 5 秒内结束");
                    }
                }

                _logger.LogInformation(LogEvents.ServiceStopped, "EventTriggerEngine 已停止");
            }
            catch (Exception ex)
            {
                _logger.LogError(LogEvents.CriticalException, ex, "EventTriggerEngine 停止过程中发生异常");
                throw;
            }
        }
    }
}