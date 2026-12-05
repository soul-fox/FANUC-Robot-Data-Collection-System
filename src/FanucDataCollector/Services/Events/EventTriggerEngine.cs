using FanucDataCollector.Data;
using FanucDataCollector.Services.Events.ActionFlows;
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
using static FanucDataCollector.Services.Events.TriggerRule;

namespace FanucDataCollector.Services.Events
{
    public enum TriggerEngineStatus
    {
        Stopped = 0,
        Starting = 1,
        Running = 2,
        Failed = 3
    }

    public class EventTriggerEngine
    {
        private readonly ChannelReader<object> _reader;
        private readonly ILogger<EventTriggerEngine> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly LogContextService _logContext;  // 新增
        private readonly HealthMetricsService _healthMetrics;
        private readonly ITriggerRuleActionExecutor _actionExecutor;
        private readonly IActionFlowExecutor _actionFlowExecutor;

        //注入共享存储
        private readonly IActiveSessionStore _activeSessionStore;

        private CancellationTokenSource? _cts;
        private Task? _listenTask;
        private Task? _timeoutTask;

        /// <summary>按设备分片：同设备串行、跨设备并行，避免一台设备的慢动作拖死其它设备。</summary>
        private readonly ConcurrentDictionary<string, DeviceEventShard> _deviceShards
            = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>引擎生命周期状态（启动失败 / 监听环异常会标 Failed）</summary>
        public TriggerEngineStatus Status { get; private set; } = TriggerEngineStatus.Stopped;

        /// <summary>最近一次失败原因（Status=Failed 时有值）</summary>
        public string? LastError { get; private set; }

        // 缓存触发规则（Key = DeviceName_SignalName → 同信号可挂多条不同 Purpose/动作规则）
        private readonly ConcurrentDictionary<string, List<TriggerRule>> _triggerRules = new(StringComparer.OrdinalIgnoreCase);

        // 设备级报警规则（RulePurpose = RecordingWindowAlarm），与触发规则分离，避免覆盖 MainSession/RecordingWindow
        private readonly ConcurrentDictionary<string, List<TriggerRule>> _deviceAlarmRules = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 始终监控的布尔报警（未绑定监控开启规则的 BoolTrue/BoolFalse）。
        /// Key1=DeviceName, Key2=MonitoredSignalConfigId
        /// </summary>
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<long, AlarmConfiguration>> _continuousBoolAlarms
            = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>始终监控布尔报警边沿去重 Key=Device|SignalId</summary>
        private readonly ConcurrentDictionary<string, byte> _continuousBoolAlarmActive = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>热加载合并：多请求只跑最新一轮，避免串行阻塞配置 API。</summary>
        private int _reloadEpoch;
        private readonly SemaphoreSlim _reloadMutex = new(1, 1);

        private static readonly System.Text.Json.JsonSerializerOptions AlarmJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        // 通过共享存储访问
        private ConcurrentDictionary<string, ProcessSession> _activeSessions => _activeSessionStore.ActiveSessions;

        // 记录每个触发信号的上一次值（用于判断上升沿）
        private readonly ConcurrentDictionary<string, bool> _lastTriggerValues = new();

        // 正在进行的 Recording Window（Key = deviceName + "_" + triggerSignalName）
        private readonly ConcurrentDictionary<string, RecordingWindow> _activeRecordingWindows = new();

        /// <summary>
        /// 设备级暂存设定中心值（Key1=DeviceName, Key2=MonitoredSignalConfigId）。
        /// 由 InstantEvent / 小记录窗口的 CaptureOnly 配置写入，供后续 Monitor 锁存使用。
        /// </summary>
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<long, double>> _pendingThresholdCenters
            = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// InstantEvent 数值条件边沿去重（避免条件持续为真时重复触发）
        /// </summary>
        private readonly ConcurrentDictionary<string, bool> _lastInstantNumericActive = new();

        private readonly InfluxDB.Client.InfluxDBClient? _influxClient;

        private readonly InfluxDBOptions? _influxOptions;

        private readonly FanucRobotManager _robotManager;

       

        public EventTriggerEngine(
            IEventPublisher publisher,
            ILogger<EventTriggerEngine> logger,
            IServiceScopeFactory scopeFactory,
            LogContextService logContext,  // 新增
            HealthMetricsService healthMetrics,  // 新增
            IActiveSessionStore activeSessionStore,  // 新增
            FanucRobotManager robotManager,
            ITriggerRuleActionExecutor actionExecutor,
            IActionFlowExecutor actionFlowExecutor,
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
            _robotManager = robotManager;
            _actionExecutor = actionExecutor;
            _actionFlowExecutor = actionFlowExecutor;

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
        /// 启动事件监听（在 Program.cs 中 await；启动阶段失败会抛出供 fail-fast）
        /// </summary>
        public async Task StartAsync(CancellationToken stoppingToken)
        {
            Status = TriggerEngineStatus.Starting;
            LastError = null;

            try
            {
                _cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

                // 启动时从数据库加载触发规则
                await LoadTriggerRulesFromDatabaseAsync().ConfigureAwait(false);

                // 服务启动时恢复之前未结束的会话
                await RecoverRunningSessionsAsync().ConfigureAwait(false);

                // 启动事件分发环：按设备写入分片队列，各设备独立 worker 串行处理
                _listenTask = Task.Run(async () =>
                {
                    _logger.LogInformation(LogEvents.ServiceStarted,
                        "EventTriggerEngine 已启动，按设备分片监听信号变化事件...");

                    await foreach (var @event in _reader.ReadAllAsync(_cts.Token))
                    {
                        try
                        {
                            if (@event is SignalChangedEvent signalEvent)
                                DispatchToDeviceShard(signalEvent);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(LogEvents.CriticalException, ex,
                                "分发信号变化事件到设备分片时发生异常");
                        }
                    }
                }, _cts.Token);
                ObserveBackgroundTask(_listenTask, "事件分发环");

                // 启动定时任务，清理过期会话
                _timeoutTask = Task.Run(
                    async () => await CheckTimeoutSessionsAsync(_cts.Token).ConfigureAwait(false),
                    _cts.Token);
                ObserveBackgroundTask(_timeoutTask, "会话超时检查");

                Status = TriggerEngineStatus.Running;
                _logger.LogInformation("EventTriggerEngine 启动完成，Status=Running");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                Status = TriggerEngineStatus.Stopped;
                LastError = null;
                throw;
            }
            catch (Exception ex)
            {
                Status = TriggerEngineStatus.Failed;
                LastError = ex.Message;
                _logger.LogError(ex, "EventTriggerEngine 启动失败，Status=Failed");
                try { _cts?.Cancel(); } catch { /* ignore */ }
                throw;
            }
        }

        /// <summary>后台环异常退出时记日志并标记 Failed（取消停止除外）</summary>
        private void ObserveBackgroundTask(Task task, string name)
        {
            _ = task.ContinueWith(
                t =>
                {
                    var ex = t.Exception?.GetBaseException();
                    if (ex is OperationCanceledException)
                        return;

                    Status = TriggerEngineStatus.Failed;
                    LastError = ex?.Message ?? $"{name} 异常结束";
                    _logger.LogError(
                        ex,
                        "EventTriggerEngine 后台任务失败：{Name}，Status=Failed，Msg={Msg}",
                        name,
                        LastError);
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }

        /// <summary>将事件投递到对应设备分片（同设备 FIFO 串行）。</summary>
        private void DispatchToDeviceShard(SignalChangedEvent signalEvent)
        {
            var deviceKey = string.IsNullOrWhiteSpace(signalEvent.DeviceName)
                ? "_unknown"
                : signalEvent.DeviceName.Trim();

            var shard = _deviceShards.GetOrAdd(deviceKey, static key =>
            {
                var channel = Channel.CreateUnbounded<SignalChangedEvent>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });
                return new DeviceEventShard(key, channel);
            });

            // 首次创建分片时拉起专属 worker（同设备永远单消费者）
            if (shard.EnsureWorkerStarted(worker =>
                {
                    var token = _cts?.Token ?? CancellationToken.None;
                    var task = Task.Run(() => RunDeviceShardAsync(shard, token), CancellationToken.None);
                    ObserveBackgroundTask(task, $"设备分片:{shard.DeviceKey}");
                    return task;
                }))
            {
                _logger.LogInformation("已创建设备事件分片 Device={Device}", deviceKey);
            }

            if (!shard.Writer.TryWrite(signalEvent))
            {
                _logger.LogWarning(
                    "设备分片写入失败（已完成？）Device={Device} Signal={Signal}",
                    deviceKey, signalEvent.SignalName);
            }
        }

        private async Task RunDeviceShardAsync(DeviceEventShard shard, CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var signalEvent in shard.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
                {
                    try
                    {
                        await ProcessSignalChangedEventAsync(signalEvent).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(LogEvents.CriticalException, ex,
                            "处理信号变化事件异常 Device={Device} Signal={Signal}",
                            signalEvent.DeviceName, signalEvent.SignalName);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // shutdown
            }
        }

        private sealed class DeviceEventShard
        {
            private readonly object _workerGate = new();
            private Task? _worker;

            public DeviceEventShard(string deviceKey, Channel<SignalChangedEvent> channel)
            {
                DeviceKey = deviceKey;
                Channel = channel;
            }

            public string DeviceKey { get; }
            public Channel<SignalChangedEvent> Channel { get; }
            public ChannelWriter<SignalChangedEvent> Writer => Channel.Writer;
            public ChannelReader<SignalChangedEvent> Reader => Channel.Reader;
            public Task? Worker => _worker;

            /// <summary>若尚未启动 worker 则启动，返回是否为本次新启动。</summary>
            public bool EnsureWorkerStarted(Func<DeviceEventShard, Task> start)
            {
                if (_worker != null) return false;
                lock (_workerGate)
                {
                    if (_worker != null) return false;
                    _worker = start(this);
                    return true;
                }
            }

            public void Complete() => Channel.Writer.TryComplete();
        }

        /// <summary>
        /// 热重载触发规则（可 await；内部合并并发请求，只执行最新一轮加载）
        /// </summary>
        public Task ReloadRulesAsync()
        {
            return ReloadRulesCoalescedAsync();
        }

        /// <summary>
        /// 配置变更后通知热加载：不阻塞 HTTP 响应，后台合并执行。
        /// </summary>
        public void NotifyRulesChanged()
        {
            _ = ReloadRulesCoalescedAsync().ContinueWith(
                t =>
                {
                    if (t.IsFaulted)
                        _logger.LogError(t.Exception?.GetBaseException(), "后台热加载触发规则失败");
                },
                TaskContinuationOptions.OnlyOnFaulted);
        }

        private async Task ReloadRulesCoalescedAsync()
        {
            var epoch = Interlocked.Increment(ref _reloadEpoch);
            await _reloadMutex.WaitAsync().ConfigureAwait(false);
            try
            {
                // 等待期间若又有更新，循环加载直到追上最新 epoch
                while (true)
                {
                    var seen = Volatile.Read(ref _reloadEpoch);
                    await LoadTriggerRulesFromDatabaseAsync().ConfigureAwait(false);
                    if (seen == Volatile.Read(ref _reloadEpoch))
                        break;

                    _logger.LogDebug(
                        "触发规则在加载期间又有变更，继续合并加载 Epoch={Seen}->{Current}",
                        seen, Volatile.Read(ref _reloadEpoch));
                }

                if (epoch != Volatile.Read(ref _reloadEpoch))
                {
                    // 已被更新的 epoch 覆盖，属正常合并
                }
            }
            finally
            {
                _reloadMutex.Release();
            }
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

                // ✅ 一次查 FANUC + 西门子；必须按 DeviceType 分表，避免跨表 SignalConfigId 自增碰撞误挂设备
                var fanucRules = await (
                    from rule in dbContext.TriggerRules.AsNoTracking()
                    join signal in dbContext.SignalFanucConfigs.AsNoTracking() on rule.SignalConfigId equals signal.Id
                    join device in dbContext.DeviceConfigs.AsNoTracking() on signal.DeviceConfigId equals device.Id
                    where rule.EnableTrigger
                          && (rule.DeviceType == null
                              || rule.DeviceType == ""
                              || rule.DeviceType == "FANUC"
                              || rule.DeviceType == "Fanuc"
                              || rule.DeviceType == "fanuc")
                    select new
                    {
                        rule,
                        device.DeviceType,
                        device.DeviceName,
                        signal.SignalName,
                        signal.AddressType,
                        Address = (int?)signal.Address
                    }
                ).ToListAsync();

                // DeviceType 以规则字段为准；同时接受空值（靠西门子信号表 join 保证归属），
                // 避免前端漏写 DeviceType 导致规则永不进内存、写入/采集均无 InstantEvent。
                // 注意：已标明 FANUC 的规则不会进本查询（第一段 OR 不含 FANUC）。
                var siemensRules = await (
                    from rule in dbContext.TriggerRules.AsNoTracking()
                    join signal in dbContext.SignalSiemensConfigs.AsNoTracking() on rule.SignalConfigId equals signal.Id
                    join device in dbContext.DeviceConfigs.AsNoTracking() on signal.DeviceConfigId equals device.Id
                    where rule.EnableTrigger
                          && (rule.DeviceType == null
                              || rule.DeviceType == ""
                              || rule.DeviceType == "SIEMENS_S7"
                              || rule.DeviceType == "SIEMENS"
                              || rule.DeviceType == "Siemens"
                              || rule.DeviceType == "S7"
                              || rule.DeviceType == "s7")
                    select new
                    {
                        rule,
                        device.DeviceType,
                        device.DeviceName,
                        signal.SignalName,
                        signal.AddressType,
                        Address = (int?)null
                    }
                ).ToListAsync();

                var ruleDetails = fanucRules.Concat(siemensRules).ToList();

                // 先在本地组装，再整体替换，缩短内存窗口不一致时间
                var nextTriggers = new Dictionary<string, List<TriggerRule>>(StringComparer.OrdinalIgnoreCase);
                var nextAlarms = new Dictionary<string, List<TriggerRule>>(StringComparer.OrdinalIgnoreCase);

                int loadedCount = 0;
                int alarmRuleCount = 0;
                int overwrittenSkipped = 0;

                foreach (var item in ruleDetails)
                {
                    var key = $"{item.DeviceName}_{item.SignalName}";

                    var triggerRule = new TriggerRule
                    {
                        Id = item.rule.Id,
                        DeviceType = item.DeviceType,
                        DeviceName = item.DeviceName,
                        SignalConfigId = item.rule.SignalConfigId,
                        SignalName = item.SignalName,
                        AddressType = item.AddressType,
                        Address = item.Address ?? 0,
                        RulePurpose = item.rule.RulePurpose ?? "MainSession",
                        TriggerCondition = item.rule.TriggerCondition,
                        TriggerOperator = item.rule.TriggerOperator,
                        TriggerThreshold = item.rule.TriggerThreshold,
                        TriggerValue = item.rule.TriggerValue,
                        SessionTimeoutSeconds = item.rule.SessionTimeoutSeconds,
                        RecordSignals = item.rule.RecordSignals,
                        ProductAcquisitionStrategy = item.rule.ProductAcquisitionStrategy,
                        ParameterMapping = item.rule.ParameterMapping,
                        AlarmConfig = item.rule.AlarmConfig,
                        Actions = item.rule.Actions,
                        ActionFlowId = item.rule.ActionFlowId
                    };

                    // RecordingWindowAlarm 不进触发字典，避免覆盖同信号的 MainSession/RecordingWindow
                    if (string.Equals(triggerRule.RulePurpose, "RecordingWindowAlarm", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!nextAlarms.TryGetValue(triggerRule.DeviceName, out var list))
                        {
                            list = new List<TriggerRule>();
                            nextAlarms[triggerRule.DeviceName] = list;
                        }
                        list.Add(triggerRule);
                        alarmRuleCount++;
                        continue;
                    }

                    if (!nextTriggers.TryGetValue(key, out var triggerList))
                    {
                        triggerList = new List<TriggerRule>();
                        nextTriggers[key] = triggerList;
                    }

                    // 同信号同 Purpose 只保留一条（后写覆盖先写），不同 Purpose 可并存
                    var samePurposeIdx = triggerList.FindIndex(r =>
                        string.Equals(r.RulePurpose, triggerRule.RulePurpose, StringComparison.OrdinalIgnoreCase));
                    if (samePurposeIdx >= 0)
                    {
                        overwrittenSkipped++;
                        _logger.LogWarning(
                            "同信号同用途多条启用规则，热加载仅保留一条 Key={Key} Purpose={Purpose} KeepId={Keep} DropId={Drop}",
                            key, triggerRule.RulePurpose, triggerRule.Id, triggerList[samePurposeIdx].Id);
                        triggerList[samePurposeIdx] = triggerRule;
                    }
                    else
                    {
                        triggerList.Add(triggerRule);
                    }
                    loadedCount++;
                }

                _triggerRules.Clear();
                foreach (var kv in nextTriggers)
                    _triggerRules[kv.Key] = kv.Value;

                _deviceAlarmRules.Clear();
                foreach (var kv in nextAlarms)
                    _deviceAlarmRules[kv.Key] = kv.Value;

                var continuousCount = RebuildContinuousBoolAlarms(nextAlarms);

                loadContext.Success(new Dictionary<string, object>
                {
                    ["RulesLoaded"] = loadedCount,
                    ["AlarmRulesLoaded"] = alarmRuleCount,
                    ["ContinuousBoolAlarms"] = continuousCount,
                    ["SamePurposeOverwrites"] = overwrittenSkipped,
                    ["SignalKeys"] = nextTriggers.Count,
                    ["QueryOptimized"] = true
                });

                _logger.LogInformation(LogEvents.ConfigurationLoaded,
                    "触发规则加载完成，触发规则 {Count} 条（信号键 {Keys}），设备报警规则 {AlarmCount} 条，始终布尔报警 {BoolCount} 项，同用途覆盖 {Overwrite}",
                    loadedCount, nextTriggers.Count, alarmRuleCount, continuousCount, overwrittenSkipped);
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

            if (!_triggerRules.TryGetValue(key, out var rules) || rules.Count == 0)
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

            // 同信号可并存多条不同 Purpose 的规则（热重载后全部生效）
            foreach (var rule in rules)
            {
            // 数值型规则必须按数值评估：Convert.ToBoolean 对任意非 0 数字都为 true，
            // 若仍走「布尔上升沿」会导致 Equals(1) 在值=2、3… 时也误触发。
            bool numericTriggered = false;
            var ruleIsNumeric = IsNumericTriggerRule(rule);
            if (signalEvent.Value != null && (ruleIsNumeric || !isBoolSignal))
            {
                numericTriggered = EvaluateTriggerCondition(rule, signalEvent.Value, lastBoolValue);
            }

            // ==================== 第三步：处理主会话（MainSession） ====================

            if (rule.RulePurpose == "MainSession")
            {
                // --- 3.1 启动条件 ---
                bool shouldStart = ruleIsNumeric
                    ? numericTriggered
                    : rule.TriggerCondition switch
                    {
                        "RisingEdge" => isRisingEdge,
                        "FallingEdge" => isFallingEdge,
                        "ValueChanged" => isBoolSignal && (lastBoolValue != currentBoolValue),
                        _ => numericTriggered
                    };

                if (shouldStart)
                {
                    // 检查该设备是否已有活跃会话
                    var existingSession = _activeSessions.Values
                        .FirstOrDefault(s => s.DeviceName == signalEvent.DeviceName);

                    if (existingSession == null)
                    {
                        // 尝试获取产品 ID（工单追溯模式跳过）
                        long? productId = null;
                        var traceMode = TryGetRuleTraceMode(rule);
                        if (!TraceModes.IsWorkOrder(traceMode)
                            && !string.IsNullOrEmpty(rule.ProductAcquisitionStrategy))
                        {
                            productId = await AcquireProductIdForMainSessionAsync(signalEvent.DeviceName, rule);
                        }

                        var sessionId = await CreateNewSessionAsync(signalEvent, rule, productId);
                        await TryExecuteRuleActionsAsync(signalEvent, rule, productId, sessionId);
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
                bool shouldStartWindow = ruleIsNumeric
                    ? numericTriggered
                    : rule.TriggerCondition switch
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
                        await TryExecuteRuleActionsAsync(signalEvent, rule, null, null);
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

            // ==================== 第五步：瞬时事件（InstantEvent） ====================
            if (string.Equals(rule.RulePurpose, "InstantEvent", StringComparison.OrdinalIgnoreCase))
            {
                bool shouldFireInstant = false;
                if (ruleIsNumeric)
                {
                    // 数值条件：仅在「未满足 → 满足」边沿触发一次（按规则 Id 去重）
                    // 不可再走「_ => isRisingEdge」：Equals 等条件名会落入 default，任意非 0 上升沿都误触发
                    var numericKey = $"{key}#{rule.Id}";
                    var wasActive = _lastInstantNumericActive.GetOrAdd(numericKey, false);
                    shouldFireInstant = numericTriggered && !wasActive;
                    _lastInstantNumericActive[numericKey] = numericTriggered;
                }
                else if (isBoolSignal)
                {
                    shouldFireInstant = rule.TriggerCondition switch
                    {
                        "RisingEdge" => isRisingEdge,
                        "FallingEdge" => isFallingEdge,
                        "ValueChanged" => lastBoolValue != currentBoolValue,
                        _ => isRisingEdge
                    };
                }
                else
                {
                    var numericKey = $"{key}#{rule.Id}";
                    var wasActive = _lastInstantNumericActive.GetOrAdd(numericKey, false);
                    shouldFireInstant = numericTriggered && !wasActive;
                    _lastInstantNumericActive[numericKey] = numericTriggered;
                }

                if (shouldFireInstant)
                {
                    await HandleInstantEventAsync(signalEvent, rule);
                    await TryExecuteRuleActionsAsync(signalEvent, rule, null, null);
                }
            }
            } // foreach rules
        }

        /// <summary>Purpose 触发成功后执行联动动作（失败不阻断 Purpose）</summary>
        private async Task TryExecuteRuleActionsAsync(
            SignalChangedEvent signalEvent,
            TriggerRule rule,
            long? productId,
            string? sessionId)
        {
            var hasFlow = rule.ActionFlowId.HasValue && rule.ActionFlowId.Value > 0;
            var hasInline = !string.IsNullOrWhiteSpace(rule.Actions);
            if (!hasFlow && !hasInline) return;
            try
            {
                var ctx = new TriggerActionContext
                {
                    Rule = rule,
                    DeviceName = signalEvent.DeviceName,
                    SignalName = signalEvent.SignalName,
                    SignalValue = signalEvent.Value?.ToString(),
                    ProductId = productId,
                    SessionId = sessionId
                };

                if (hasFlow)
                {
                    var flowResult = await _actionFlowExecutor.ExecuteByIdAsync(rule.ActionFlowId!.Value, ctx);
                    if (!flowResult.Success)
                    {
                        _logger.LogWarning(
                            "【规则动作流】执行未完全成功 RuleId={RuleId} FlowId={FlowId} Msg={Msg}",
                            rule.Id, rule.ActionFlowId, flowResult.Message);
                    }
                }
                else
                {
                    await _actionExecutor.ExecuteAsync(ctx);
                }

                // 动作链产出的工单/产品回写会话（S4）
                if (!string.IsNullOrWhiteSpace(sessionId))
                    await BindTraceIdsToSessionAsync(sessionId!, ctx.ProductId ?? productId, ctx.WorkOrderId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "【规则动作】未处理异常 RuleId={RuleId} Device={Device}",
                    rule.Id, signalEvent.DeviceName);
            }
        }

        private async Task BindTraceIdsToSessionAsync(string sessionId, long? productId, long? workOrderId)
        {
            if (!productId.HasValue && !workOrderId.HasValue) return;

            if (_activeSessions.TryGetValue(sessionId, out var mem))
            {
                if (productId.HasValue) mem.ProductId = productId;
                if (workOrderId.HasValue) mem.WorkOrderId = workOrderId;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.ProductionCycleSessions
                .FirstOrDefaultAsync(s => s.SessionId == sessionId);
            if (entity == null) return;

            if (productId.HasValue && entity.ProductId != productId)
                entity.ProductId = productId;
            if (workOrderId.HasValue && entity.WorkOrderId != workOrderId)
                entity.WorkOrderId = workOrderId;
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();

            _logger.LogInformation(
                "【会话追溯绑定】SessionId={SessionId} ProductId={ProductId} WorkOrderId={WorkOrderId}",
                sessionId, productId, workOrderId);
        }

        private static string? TryGetRuleTraceMode(TriggerRule rule)
        {
            if (string.IsNullOrWhiteSpace(rule.ProductAcquisitionStrategy)) return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(rule.ProductAcquisitionStrategy);
                if (doc.RootElement.TryGetProperty("traceMode", out var tm)
                    || doc.RootElement.TryGetProperty("TraceMode", out tm))
                    return tm.GetString();
            }
            catch { /* ignore */ }
            return null;
        }

        /// <summary>
        /// 创建新会话（同时写入数据库）
        /// 支持ProductID参数
        /// </summary>
        private async Task<string> CreateNewSessionAsync(SignalChangedEvent signalEvent, TriggerRule rule, long? productId = null)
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
                    ProductId = productId, // 新增，保存到数据库
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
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
                return sessionId;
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

            private long? _workOrderId;
            private readonly object _workOrderIdLock = new object();

            public long? WorkOrderId
            {
                get
                {
                    lock (_workOrderIdLock)
                    {
                        return _workOrderId;
                    }
                }
                set
                {
                    lock (_workOrderIdLock)
                    {
                        _workOrderId = value;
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
            public string DeviceType { get; set; } = string.Empty;
            public string TriggerSignalName { get; set; } = string.Empty;
            public DateTime StartTime { get; set; }
            public List<long> RecordSignalConfigIds { get; set; } = new();

            //新增，支持直接绑定产品
            public long? ProductId { get; set; }

            //============== 动态阈值报警相关 ==================
            /// <summary>
            /// 锁存的阈值（Key = MonitoredSignalConfigId, Value = 锁存的阈值；OutsideRange 时为下限）
            /// </summary>
            public Dictionary<long, double> LatchedThresholds { get; set; } = new();

            /// <summary>
            /// OutsideRange 锁存上限（Key = MonitoredSignalConfigId）
            /// </summary>
            public Dictionary<long, double> LatchedHighThresholds { get; set; } = new();

            /// <summary>
            /// 关联的报警规则 ID 列表
            /// </summary>
            public List<long> AlarmRuleIds { get; set; } = new();

            /// <summary>
            /// 报警配置缓存（Key = MonitoredSignalConfigId, Value = AlarmConfiguration）
            /// </summary>
            public Dictionary<long, AlarmConfiguration> AlarmConfigurations { get; set; } = new();

            /// <summary>
            /// 当前处于报警态的监控信号（边沿去重：进入报警时记录，恢复后移除）
            /// </summary>
            public ConcurrentDictionary<long, byte> ActiveAlarmSignals { get; set; } = new();

            /// <summary>
            /// 是否已锁定（窗口结束后为 true）
            /// </summary>
            public bool IsLocked { get; set; } = false;

            /// <summary>
            /// 结束时间
            /// </summary>
            public DateTime? EndTime { get; set; }

            /// <summary>
            /// 窗口是否激活
            /// </summary>
            public bool IsActive => !IsLocked && !EndTime.HasValue;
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

                        if (_triggerRules.TryGetValue(ruleKey, out var rulesForSession))
                        {
                            var rule = rulesForSession.FirstOrDefault(r =>
                                           string.Equals(r.RulePurpose, "MainSession", StringComparison.OrdinalIgnoreCase))
                                       ?? rulesForSession.FirstOrDefault();
                            if (rule != null)
                            {
                            var elapsedSeconds = (now - session.StartTime).TotalSeconds;

                            if (elapsedSeconds > rule.SessionTimeoutSeconds)
                            {
                                timeoutCount++;
                                await EndSession(session.SessionId, "Timeout");
                            }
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

                        if (_triggerRules.TryGetValue(ruleKey, out var rulesForWindow))
                        {
                            var rule = rulesForWindow.FirstOrDefault(r =>
                                           string.Equals(r.RulePurpose, "RecordingWindow", StringComparison.OrdinalIgnoreCase))
                                       ?? rulesForWindow.FirstOrDefault();
                            if (rule != null)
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

                // ==================== 产品绑定（主会话优先继承） ====================
                var (resolvedProductId, productSource) = await ResolveProductForChildEventAsync(
                    signalEvent.DeviceName,
                    rule,
                    activeSession,
                    scope,
                    bindingService,
                    writeBackToSession: true,
                    eventLabel: "RecordingWindow");
                productId = resolvedProductId;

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
                    DeviceType = rule.DeviceType ?? "Unknown",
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

                // CaptureOnly：先写入设备暂存设定值（本窗口不因此报警；可与监控开启为同一规则）
                await CapturePendingThresholdsFromRuleAsync(rule, signalEvent.DeviceName);

                // 仅当本窗口规则被配置为「监控开启规则」时才锁存并开始比对
                var alarmSources = ResolveAlarmConfigSources(rule)
                    .Where(s => !IsCaptureOnly(s.Config))
                    .ToList();
                if (alarmSources.Count > 0)
                {
                    await LatchThresholdsAsync(window, alarmSources, signalEvent.DeviceName);
                }
                // ========================================================================

                var windowKey = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";
                _activeRecordingWindows[windowKey] = window;

                windowContext.Success(new Dictionary<string, object>
                {
                    ["SnapshotId"] = entity.Id,
                    ["AssociatedSessionId"] = sessionId,
                    ["RecordSignalCount"] = window.RecordSignalConfigIds.Count,
                    ["ProductId"] = productId?.ToString() ?? "null",  // ✅ 新增日志
                    ["ProductSource"] = productSource,
                    ["AlarmRulesCount"] = window.AlarmRuleIds.Count,  // 新增
                    ["LatchedThresholdsCount"] = window.LatchedThresholds.Count  // 新增
                });

                // ✅ 优化后的日志输出
                _logger.LogInformation(LogEvents.RecordingWindowStarted,
                    "【Recording Window 开始】SnapshotId={SnapshotId}, Device={Device}, TriggerSignal={Signal}, " +
                    "AssociatedSession={SessionId}, ProductId={ProductId}, ProductSource={Source}, RecordSignals={Count}, " +
                    "AlarmRules={AlarmCount}, LatchedThresholds={ThresholdCount}",
                    entity.Id,
                    signalEvent.DeviceName,
                    signalEvent.SignalName,
                    sessionId == "" ? "无主会话" : sessionId,
                    productId?.ToString() ?? "未绑定",
                    productSource,
                    window.RecordSignalConfigIds.Count,
                    window.AlarmRuleIds.Count,
                    window.LatchedThresholds.Count);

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
                    var onNotFound = strategy.OnNotFound?.ToUpper();
                    // 工单追溯模式禁止创建/占位产品
                    if (onNotFound == "CREATEPLACEHOLDER"
                        && !TraceModes.AllowsProductCreation(strategy.TraceMode))
                    {
                        _logger.LogWarning(
                            "【产品查询失败】TraceMode=WorkOrder，禁止 CreatePlaceholder，Device={Device}",
                            deviceName);
                        return null;
                    }

                    // 根据策略处理未找到的情况
                    switch (onNotFound)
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

            /// <summary>Product（可建产品）| WorkOrder（禁止建产品）。与工单入口 TraceMode 同语义。</summary>
            [System.Text.Json.Serialization.JsonPropertyName("traceMode")]
            public string? TraceMode { get; set; }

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



        /// <summary>规则是否按数值条件触发（运算符或 Condition 名为 GreaterThan/Equals 等）。</summary>
        private static bool IsNumericTriggerRule(TriggerRule rule)
        {
            if (IsNumericOperatorName(rule.TriggerOperator))
                return true;
            // 前端 InstantEvent 数值模式会把运算符写入 TriggerCondition
            return IsNumericOperatorName(rule.TriggerCondition);
        }

        private static bool IsNumericOperatorName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            return name.Equals("GreaterThan", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("LessThan", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("Equals", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("Between", StringComparison.OrdinalIgnoreCase);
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
            var op = rule.TriggerOperator;
            if (string.IsNullOrWhiteSpace(op) && IsNumericOperatorName(rule.TriggerCondition))
                op = rule.TriggerCondition;

            if (!string.IsNullOrWhiteSpace(op) && double.TryParse(currentValue?.ToString(), out double numericValue))
            {
                _logger.LogDebug("【触发评估-数值型】Signal={Signal}, Operator={Operator}, Value={Value}, Threshold={Threshold}",
                    rule.SignalName, op, numericValue, rule.TriggerThreshold);

                switch (op.ToUpperInvariant())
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
                        // 前端「数值阈值」写在 TriggerThreshold；旧数据可能在 TriggerValue
                        var eqRaw = !string.IsNullOrWhiteSpace(rule.TriggerThreshold)
                            ? rule.TriggerThreshold
                            : rule.TriggerValue;
                        if (double.TryParse(eqRaw, out var eqValue))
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
                    op, rule.TriggerThreshold);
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















        // ==================== 动态阈值报警相关方法 ====================

        private sealed class AlarmConfigSource
        {
            public long RuleId { get; init; }
            public string Source { get; init; } = string.Empty;
            public AlarmConfiguration Config { get; init; } = null!;
        }

        /// <summary>
        /// 解析本记录窗口应启用的 Monitor 配置。
        /// 仅匹配 AlarmEnableTriggerRuleId == 当前 RecordingWindow 规则 ID 的项；
        /// CaptureOnly 永不在此返回（只更新暂存，不开启监控）。
        /// </summary>
        private List<AlarmConfigSource> ResolveAlarmConfigSources(TriggerRule recordingWindowRule)
        {
            var windowRuleId = recordingWindowRule.Id;
            var sources = new List<AlarmConfigSource>();

            // 1) 设备级 RecordingWindowAlarm：按「监控开启规则」过滤
            if (_deviceAlarmRules.TryGetValue(recordingWindowRule.DeviceName, out var deviceRules) && deviceRules.Count > 0)
            {
                foreach (var alarmRule in deviceRules)
                {
                    foreach (var config in ParseAlarmConfigurations(alarmRule.AlarmConfig).Where(c => !IsCaptureOnly(c)))
                    {
                        if (!IsAlarmEnabledForWindow(config, windowRuleId))
                            continue;

                        sources.Add(new AlarmConfigSource
                        {
                            RuleId = alarmRule.Id,
                            Source = "DeviceRecordingWindowAlarm",
                            Config = config
                        });
                    }
                }
            }

            // 2) 当前 RecordingWindow 规则自身挂的 Monitor（非 CaptureOnly），且开启规则指向自己或未填（兼容旧数据视为本窗口）
            foreach (var config in ParseAlarmConfigurations(recordingWindowRule.AlarmConfig).Where(c => !IsCaptureOnly(c)))
            {
                if (config.AlarmEnableTriggerRuleId is > 0 &&
                    config.AlarmEnableTriggerRuleId.Value != windowRuleId)
                    continue;

                // 避免与设备级重复（同一监控信号）
                if (sources.Any(s => s.Config.MonitoredSignalConfigId == config.MonitoredSignalConfigId))
                    continue;

                sources.Add(new AlarmConfigSource
                {
                    RuleId = recordingWindowRule.Id,
                    Source = "RecordingWindow",
                    Config = config
                });
            }

            if (sources.Count > 0)
            {
                _logger.LogInformation(
                    "【报警规则】窗口 RuleId={WindowRuleId} Signal={Signal} 启用监控 {Count} 项",
                    windowRuleId, recordingWindowRule.SignalName, sources.Count);
            }
            else
            {
                var configuredEnables = new List<string>();
                if (_deviceAlarmRules.TryGetValue(recordingWindowRule.DeviceName, out var listed) && listed.Count > 0)
                {
                    foreach (var alarmRule in listed)
                    {
                        foreach (var config in ParseAlarmConfigurations(alarmRule.AlarmConfig).Where(c => !IsCaptureOnly(c)))
                        {
                            configuredEnables.Add(
                                $"signal={config.MonitoredSignalConfigId},enableRule={config.AlarmEnableTriggerRuleId?.ToString() ?? "null"}");
                        }
                    }
                }

                _logger.LogInformation(
                    "【报警规则】窗口 RuleId={WindowRuleId} Signal={Signal} 无匹配监控项→不报警。" +
                    "已配置Monitor=[{Configured}]（需 AlarmEnableTriggerRuleId 等于本窗口规则ID；保存后需热加载规则）",
                    windowRuleId,
                    recordingWindowRule.SignalName,
                    configuredEnables.Count > 0 ? string.Join("; ", configuredEnables) : "无");
            }

            return sources;
        }

        /// <summary>
        /// Monitor 配置是否在本记录窗口开启：必须显式配置 AlarmEnableTriggerRuleId 且等于当前窗口规则。
        /// </summary>
        private static bool IsAlarmEnabledForWindow(AlarmConfiguration config, long windowRuleId)
        {
            return config.AlarmEnableTriggerRuleId is > 0
                   && config.AlarmEnableTriggerRuleId.Value == windowRuleId;
        }

        public static bool IsBoolAlarmCondition(string? condition)
        {
            return string.Equals(condition, "BoolTrue", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(condition, "BoolFalse", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsContinuousBoolMonitor(AlarmConfiguration config)
        {
            if (IsCaptureOnly(config)) return false;
            if (!IsBoolAlarmCondition(config.Condition)) return false;
            // 未绑定监控开启规则 → 始终监控
            return !(config.AlarmEnableTriggerRuleId is > 0);
        }

        private int RebuildContinuousBoolAlarms(Dictionary<string, List<TriggerRule>> deviceAlarms)
        {
            _continuousBoolAlarms.Clear();
            _continuousBoolAlarmActive.Clear();
            var count = 0;
            foreach (var (deviceName, rules) in deviceAlarms)
            {
                var map = new ConcurrentDictionary<long, AlarmConfiguration>();
                foreach (var alarmRule in rules)
                {
                    foreach (var config in ParseAlarmConfigurations(alarmRule.AlarmConfig).Where(IsContinuousBoolMonitor))
                    {
                        if (config.MonitoredSignalConfigId <= 0) continue;
                        map[config.MonitoredSignalConfigId] = config;
                        count++;
                    }
                }

                if (map.Count > 0)
                    _continuousBoolAlarms[deviceName] = map;
            }

            return count;
        }

        /// <summary>取设备上始终监控的布尔报警配置（按信号配置 Id）</summary>
        public bool TryGetContinuousBoolAlarm(string deviceName, long signalConfigId, out AlarmConfiguration? config)
        {
            config = null;
            if (string.IsNullOrWhiteSpace(deviceName)) return false;
            if (!_continuousBoolAlarms.TryGetValue(deviceName.Trim(), out var map)) return false;
            if (!map.TryGetValue(signalConfigId, out var found)) return false;
            config = found;
            return true;
        }

        /// <summary>布尔始终报警边沿：首次进入报警返回 true</summary>
        public bool TryBeginContinuousBoolAlarm(string deviceName, long signalConfigId)
        {
            var key = $"{deviceName.Trim()}|{signalConfigId}";
            return _continuousBoolAlarmActive.TryAdd(key, 0);
        }

        public void EndContinuousBoolAlarm(string deviceName, long signalConfigId)
        {
            var key = $"{deviceName.Trim()}|{signalConfigId}";
            _continuousBoolAlarmActive.TryRemove(key, out _);
        }

        /// <summary>
        /// 解析 AlarmConfig JSON（支持单对象或数组）
        /// </summary>
        private List<AlarmConfiguration> ParseAlarmConfigurations(string? alarmConfigJson)
        {
            if (string.IsNullOrWhiteSpace(alarmConfigJson))
                return new List<AlarmConfiguration>();

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(alarmConfigJson);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    return System.Text.Json.JsonSerializer.Deserialize<List<AlarmConfiguration>>(
                               alarmConfigJson, AlarmJsonOptions)
                           ?? new List<AlarmConfiguration>();
                }

                var single = System.Text.Json.JsonSerializer.Deserialize<AlarmConfiguration>(
                    alarmConfigJson, AlarmJsonOptions);
                return single != null
                    ? new List<AlarmConfiguration> { single }
                    : new List<AlarmConfiguration>();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "【报警规则】AlarmConfig JSON 解析失败");
                return new List<AlarmConfiguration>();
            }
        }

        /// <summary>
        /// 锁存动态阈值（在 RecordingWindow 启动时调用）
        /// </summary>
        private static bool IsCaptureOnly(AlarmConfiguration config)
        {
            return string.Equals(config.AlarmRole, "CaptureOnly", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPercentOffset(AlarmConfiguration config)
        {
            return string.Equals(config.ThresholdOffsetMode, "Percent", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 按偏移模式将中心值转换为最终阈值（单侧）或上下限（OutsideRange）
        /// </summary>
        private static (double threshold, double? highThreshold) ApplyOffsetToCenter(
            double center,
            AlarmConfiguration alarmConfig,
            bool isOutsideRange)
        {
            if (isOutsideRange)
            {
                double half = IsPercentOffset(alarmConfig)
                    ? Math.Abs(center * alarmConfig.ThresholdOffset / 100.0)
                    : Math.Abs(alarmConfig.ThresholdOffset);
                return (center - half, center + half);
            }

            double single = IsPercentOffset(alarmConfig)
                ? center * (1.0 + alarmConfig.ThresholdOffset / 100.0)
                : center + alarmConfig.ThresholdOffset;
            return (single, null);
        }

        private void SetPendingThresholdCenter(string deviceName, long monitoredSignalConfigId, double center)
        {
            var deviceMap = _pendingThresholdCenters.GetOrAdd(
                deviceName,
                _ => new ConcurrentDictionary<long, double>());
            deviceMap[monitoredSignalConfigId] = center;
            _logger.LogInformation(
                "【阈值暂存】Device={Device}, MonitoredSignal={SignalId}, Center={Center:F2}",
                deviceName, monitoredSignalConfigId, center);
        }

        private bool TryGetPendingThresholdCenter(string deviceName, long monitoredSignalConfigId, out double center)
        {
            center = 0;
            if (!_pendingThresholdCenters.TryGetValue(deviceName, out var deviceMap))
                return false;
            return deviceMap.TryGetValue(monitoredSignalConfigId, out center);
        }

        /// <summary>
        /// 从规则 AlarmConfig 中提取 CaptureOnly 项，读取来源信号并写入设备暂存
        /// </summary>
        private async Task CapturePendingThresholdsFromRuleAsync(TriggerRule rule, string deviceName)
        {
            var configs = ParseAlarmConfigurations(rule.AlarmConfig)
                .Where(IsCaptureOnly)
                .ToList();
            if (configs.Count == 0)
                return;

            foreach (var config in configs)
            {
                if (config.MonitoredSignalConfigId <= 0)
                {
                    _logger.LogWarning("【阈值捕获】RuleId={RuleId} 未配置 MonitoredSignalConfigId，跳过", rule.Id);
                    continue;
                }

                if (!string.Equals(config.ThresholdSourceType, "FromSignal", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(config.ThresholdSourceType, "Static", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("【阈值捕获】RuleId={RuleId} 不支持的 ThresholdSourceType={Type}",
                        rule.Id, config.ThresholdSourceType);
                    continue;
                }

                double? center = null;
                if (string.Equals(config.ThresholdSourceType, "Static", StringComparison.OrdinalIgnoreCase))
                {
                    center = config.ThresholdStaticValue;
                }
                else
                {
                    center = await ReadThresholdSourceValueAsync(deviceName, rule.DeviceType, config);
                }

                if (!center.HasValue)
                {
                    _logger.LogWarning("【阈值捕获】RuleId={RuleId} 未能得到中心值，跳过", rule.Id);
                    continue;
                }

                SetPendingThresholdCenter(deviceName, config.MonitoredSignalConfigId, center.Value);
            }
        }

        /// <summary>
        /// 读取阈值来源值（优先信号配置 ID，兼容 FANUC 地址；其它设备类型预留扩展点）
        /// </summary>
        private async Task<double?> ReadThresholdSourceValueAsync(
            string deviceName,
            string? deviceType,
            AlarmConfiguration alarmConfig)
        {
            var type = (deviceType ?? string.Empty).ToUpperInvariant();

            // 多设备：优先通过信号配置 ID 解析地址语义
            if (alarmConfig.ThresholdSourceSignalConfigId is > 0)
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                if (type is "" or "FANUC")
                {
                    var signal = await dbContext.SignalFanucConfigs
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Id == alarmConfig.ThresholdSourceSignalConfigId.Value);
                    if (signal == null)
                    {
                        _logger.LogWarning(
                            "【阈值读取】信号配置不存在，SignalConfigId={Id}, DeviceType={DeviceType}",
                            alarmConfig.ThresholdSourceSignalConfigId, deviceType ?? "FANUC");
                        return null;
                    }

                    return await ReadFanucAddressAsync(deviceName, signal.AddressType, signal.Address);
                }

                // 后续 SIEMENS_S7 / Modbus：在此按类型查对应信号表并调用对应 Communication
                _logger.LogWarning(
                    "【阈值读取】设备类型 {DeviceType} 的信号读取尚未接入，SignalConfigId={Id}",
                    deviceType, alarmConfig.ThresholdSourceSignalConfigId);
                return null;
            }

            // FANUC 兼容：直接使用地址字段
            if (!string.IsNullOrEmpty(alarmConfig.ThresholdSourceAddressType)
                && alarmConfig.ThresholdSourceAddress.HasValue)
            {
                if (type is not ("" or "FANUC"))
                {
                    _logger.LogWarning(
                        "【阈值读取】地址字段仅为 FANUC 兼容回退，DeviceType={DeviceType} 请改用 ThresholdSourceSignalConfigId",
                        deviceType);
                    return null;
                }

                return await ReadFanucAddressAsync(
                    deviceName,
                    alarmConfig.ThresholdSourceAddressType,
                    alarmConfig.ThresholdSourceAddress.Value);
            }

            _logger.LogWarning("【阈值读取】未配置 ThresholdSourceSignalConfigId 或地址字段");
            return null;
        }

        private async Task<double?> ReadFanucAddressAsync(string deviceName, string? addressType, int address)
        {
            var communication = _robotManager.Get(deviceName);
            if (communication == null || !communication.IsConnected)
            {
                _logger.LogWarning("【阈值读取】设备未连接，Device={Device}", deviceName);
                return null;
            }

            try
            {
                return (addressType ?? string.Empty).ToUpperInvariant() switch
                {
                    "R" => await communication.ReadRAsync(address),
                    "GI" => await communication.ReadGIAsync(address),
                    "GO" => await communication.ReadGOAsync(address),
                    "DI" => await communication.ReadDIAsync(address) ? 1.0 : 0.0,
                    "DO" => await communication.ReadDOAsync(address) ? 1.0 : 0.0,
                    _ => null
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "【阈值读取】FANUC 读取失败，Address={Type}[{Addr}]", addressType, address);
                return null;
            }
        }

        /// <summary>
        /// 瞬时事件：写库快照 + 可选产品绑定 + CaptureOnly 更新暂存设定值
        /// </summary>
        private async Task HandleInstantEventAsync(SignalChangedEvent signalEvent, TriggerRule rule)
        {
            using var op = _logContext.BeginOperation("InstantEvent", signalEvent.DeviceName, new Dictionary<string, object>
            {
                ["RuleId"] = rule.Id,
                ["TriggerSignal"] = signalEvent.SignalName
            });

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

                var activeSession = _activeSessions.Values
                    .FirstOrDefault(s => s.DeviceName.Equals(signalEvent.DeviceName, StringComparison.OrdinalIgnoreCase));

                var bindingService = scope.ServiceProvider.GetRequiredService<IProductBindingService>();
                var (productId, productSource) = await ResolveProductForChildEventAsync(
                    signalEvent.DeviceName,
                    rule,
                    activeSession,
                    scope,
                    bindingService,
                    writeBackToSession: true,
                    eventLabel: "InstantEvent");

                var entity = new EventSnapshotEntity
                {
                    SessionId = activeSession?.SessionId ?? string.Empty,
                    DeviceType = rule.DeviceType ?? "Unknown",
                    SignalConfigId = rule.SignalConfigId,
                    SnapshotType = "Instant",
                    EventType = "InstantTrigger",
                    TriggerSignalName = signalEvent.SignalName,
                    StartTimestamp = DateTime.UtcNow,
                    EndTimestamp = DateTime.UtcNow,
                    DurationSeconds = 0,
                    Description = string.IsNullOrWhiteSpace(rule.AlarmConfig)
                        ? $"InstantEvent by {signalEvent.SignalName}"
                        : $"InstantEvent by {signalEvent.SignalName} (含设定值捕获)",
                    ProductId = productId,
                    SnapshotData = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        TriggerValue = signalEvent.Value?.ToString(),
                        RuleId = rule.Id,
                        RulePurpose = rule.RulePurpose,
                        ProductSource = productSource
                    }),
                    CreatedAt = DateTime.UtcNow
                };

                await dbContext.EventSnapshots.AddAsync(entity);
                await dbContext.SaveChangesAsync();

                await CapturePendingThresholdsFromRuleAsync(rule, signalEvent.DeviceName);

                op.Success(new Dictionary<string, object>
                {
                    ["SnapshotId"] = entity.Id,
                    ["ProductId"] = productId?.ToString() ?? "null",
                    ["ProductSource"] = productSource
                });

                _logger.LogInformation(
                    "【InstantEvent】SnapshotId={SnapshotId}, Device={Device}, Signal={Signal}, ProductId={ProductId}, ProductSource={Source}",
                    entity.Id, signalEvent.DeviceName, signalEvent.SignalName,
                    productId?.ToString() ?? "未绑定", productSource);
            }
            catch (Exception ex)
            {
                op.Failure(ex);
                _logger.LogError(ex, "处理 InstantEvent 失败，Device={Device}, Signal={Signal}",
                    signalEvent.DeviceName, signalEvent.SignalName);
            }
        }

        /// <summary>
        /// 子事件（RecordingWindow / InstantEvent）产品解析：
        /// 1) 有活跃主会话且已绑定产品 → 优先继承；
        /// 2) 否则若规则配置了获取策略 → 读参数匹配，并可回写主会话；
        /// 3) 仍无则保持未绑定。
        /// </summary>
        private async Task<(long? ProductId, string ProductSource)> ResolveProductForChildEventAsync(
            string deviceName,
            TriggerRule rule,
            ProcessSession? activeSession,
            IServiceScope scope,
            IProductBindingService bindingService,
            bool writeBackToSession,
            string eventLabel)
        {
            // 优先继承主会话产品（主会话下的记录/瞬时事件统一走这条）
            if (activeSession?.ProductId.HasValue == true)
            {
                _logger.LogInformation(
                    "【{Event}-继承主会话】SessionId={SessionId}, ProductId={ProductId}, Device={Device}",
                    eventLabel, activeSession.SessionId, activeSession.ProductId.Value, deviceName);
                return (activeSession.ProductId, "继承主会话");
            }

            long? productId = null;
            var productSource = activeSession != null ? "主会话未绑定产品" : "无主会话";

            var canAcquire = !string.IsNullOrEmpty(rule.ProductAcquisitionStrategy)
                             && !string.IsNullOrEmpty(rule.ParameterMapping);

            if (canAcquire)
            {
                _logger.LogInformation(
                    "【{Event}-策略获取】主会话无产品或无主会话，尝试参数匹配，Device={Device}",
                    eventLabel, deviceName);

                productId = await AcquireProductFromParametersAsync(deviceName, rule, scope);
                if (productId.HasValue)
                {
                    productSource = "机器人参数匹配";

                    if (writeBackToSession
                        && activeSession != null
                        && !activeSession.ProductId.HasValue)
                    {
                        await bindingService.BindProductToSessionAsync(
                            activeSession.SessionId,
                            productId.Value,
                            source: $"{eventLabel}Triggered");

                        _logger.LogInformation(
                            "【{Event} 回写主会话】SessionId={SessionId}, ProductId={ProductId}",
                            eventLabel, activeSession.SessionId, productId.Value);
                    }
                }
                else
                {
                    _logger.LogWarning(
                        "【{Event}-策略未匹配】未找到产品，Device={Device}, 当前来源={Source}",
                        eventLabel, deviceName, productSource);
                }
            }
            else if (activeSession != null)
            {
                _logger.LogDebug(
                    "【{Event}】主会话未绑定产品且本规则无获取策略，不绑定产品，Device={Device}",
                    eventLabel, deviceName);
            }

            return (productId, productSource);
        }

        private async Task LatchThresholdsAsync(
            RecordingWindow window,
            List<AlarmConfigSource> alarmSources,
            string deviceName)
        {
            var latchedThresholds = new Dictionary<long, double>();
            var latchedHighThresholds = new Dictionary<long, double>();
            var alarmConfigurations = new Dictionary<long, AlarmConfiguration>();

            foreach (var source in alarmSources)
            {
                try
                {
                    var alarmConfig = source.Config;
                    if (alarmConfig.MonitoredSignalConfigId <= 0)
                    {
                        _logger.LogWarning("【阈值锁存】RuleId={RuleId} 未配置 MonitoredSignalConfigId，跳过", source.RuleId);
                        continue;
                    }

                    double? threshold = null;
                    double? highThreshold = null;
                    var isOutsideRange = string.Equals(alarmConfig.Condition, "OutsideRange", StringComparison.OrdinalIgnoreCase);

                    // 布尔条件：直接锁存 1/0，无需静态阈值输入
                    if (IsBoolAlarmCondition(alarmConfig.Condition))
                    {
                        threshold = string.Equals(alarmConfig.Condition, "BoolTrue", StringComparison.OrdinalIgnoreCase)
                            ? 1.0
                            : 0.0;
                        _logger.LogInformation(
                            "【阈值锁存-布尔】RuleId={RuleId}, Source={Source}, MonitoredSignal={SignalId}, Condition={Condition}, Threshold={Threshold}",
                            source.RuleId, source.Source, alarmConfig.MonitoredSignalConfigId,
                            alarmConfig.Condition, threshold);
                    }
                    else if (string.Equals(alarmConfig.ThresholdSourceType, "Static", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isOutsideRange)
                        {
                            var low = alarmConfig.ThresholdLowValue ?? alarmConfig.ThresholdStaticValue;
                            var high = alarmConfig.ThresholdHighValue;
                            if (!low.HasValue || !high.HasValue)
                            {
                                _logger.LogWarning(
                                    "【阈值锁存】OutsideRange 静态双阈值不完整，RuleId={RuleId}，跳过",
                                    source.RuleId);
                                continue;
                            }

                            threshold = low.Value;
                            highThreshold = high.Value;
                        }
                        else
                        {
                            if (!alarmConfig.ThresholdStaticValue.HasValue)
                            {
                                _logger.LogWarning("【阈值锁存】静态阈值未配置，RuleId={RuleId}，跳过", source.RuleId);
                                continue;
                            }

                            threshold = alarmConfig.ThresholdStaticValue.Value;
                        }

                        _logger.LogInformation(
                            "【阈值锁存-静态】RuleId={RuleId}, Source={Source}, MonitoredSignal={SignalId}, Threshold={Threshold}, High={High}",
                            source.RuleId, source.Source, alarmConfig.MonitoredSignalConfigId,
                            threshold, highThreshold?.ToString() ?? "-");
                    }
                    else if (string.Equals(alarmConfig.ThresholdSourceType, "FromSignal", StringComparison.OrdinalIgnoreCase))
                    {
                        // 优先使用 InstantEvent / 小窗口事先捕获的暂存中心值
                        double center;
                        string centerSource;
                        if (TryGetPendingThresholdCenter(deviceName, alarmConfig.MonitoredSignalConfigId, out var pending))
                        {
                            center = pending;
                            centerSource = "Pending";
                        }
                        else
                        {
                            var readValue = await ReadThresholdSourceValueAsync(
                                deviceName, window.DeviceType, alarmConfig);
                            if (!readValue.HasValue)
                            {
                                _logger.LogWarning("【阈值锁存】动态阈值读取失败，跳过本次规则，RuleId={RuleId}", source.RuleId);
                                continue;
                            }

                            center = readValue.Value;
                            centerSource = "LiveRead";
                        }

                        (threshold, highThreshold) = ApplyOffsetToCenter(center, alarmConfig, isOutsideRange);

                        _logger.LogInformation(
                            "【阈值锁存-动态】RuleId={RuleId}, Source={Source}, CenterSource={CenterSource}, " +
                            "MonitoredSignal={SignalId}, Center={Center:F2}, OffsetMode={Mode}, Offset={Offset:F2}, " +
                            "Threshold={Threshold:F2}, High={High}",
                            source.RuleId, source.Source, centerSource,
                            alarmConfig.MonitoredSignalConfigId, center,
                            alarmConfig.ThresholdOffsetMode, alarmConfig.ThresholdOffset,
                            threshold.Value, highThreshold?.ToString("F2") ?? "-");
                    }
                    else
                    {
                        _logger.LogWarning(
                            "【阈值锁存】未知 ThresholdSourceType={Type}，RuleId={RuleId}，跳过",
                            alarmConfig.ThresholdSourceType, source.RuleId);
                        continue;
                    }

                    if (!threshold.HasValue)
                        continue;

                    latchedThresholds[alarmConfig.MonitoredSignalConfigId] = threshold.Value;
                    if (highThreshold.HasValue)
                        latchedHighThresholds[alarmConfig.MonitoredSignalConfigId] = highThreshold.Value;

                    alarmConfigurations[alarmConfig.MonitoredSignalConfigId] = alarmConfig;
                    if (!window.AlarmRuleIds.Contains(source.RuleId))
                        window.AlarmRuleIds.Add(source.RuleId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "【阈值锁存】处理规则 ID={RuleId} 时发生异常", source.RuleId);
                }
            }

            window.LatchedThresholds = latchedThresholds;
            window.LatchedHighThresholds = latchedHighThresholds;
            window.AlarmConfigurations = alarmConfigurations;

            _logger.LogInformation(
                "【阈值锁存完成】SnapshotId={SnapshotId}, 锁存 {Count} 个阈值",
                window.SnapshotId, latchedThresholds.Count);
        }

        // ============================================================

        public async Task StopAsync()
        {
            _logger.LogInformation(LogEvents.ServiceStopping, "EventTriggerEngine 正在停止...");

            try
            {
                _cts?.Cancel();

                // 结束各设备分片写入，促使 worker 退出
                foreach (var shard in _deviceShards.Values)
                    shard.Complete();

                // 等待分发环 + 分片 worker + 超时检查（最多几秒）
                var bg = new List<Task>();
                if (_listenTask != null) bg.Add(_listenTask);
                if (_timeoutTask != null) bg.Add(_timeoutTask);
                foreach (var shard in _deviceShards.Values)
                {
                    if (shard.Worker != null) bg.Add(shard.Worker);
                }

                if (bg.Count > 0)
                {
                    try
                    {
                        await Task.WhenAny(Task.WhenAll(bg), Task.Delay(3000)).ConfigureAwait(false);
                    }
                    catch
                    {
                        /* 取消引发的异常忽略 */
                    }
                }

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

                Status = TriggerEngineStatus.Stopped;
                LastError = null;
                _logger.LogInformation(LogEvents.ServiceStopped, "EventTriggerEngine 已停止，Status=Stopped");
            }
            catch (Exception ex)
            {
                Status = TriggerEngineStatus.Failed;
                LastError = ex.Message;
                _logger.LogError(LogEvents.CriticalException, ex, "EventTriggerEngine 停止过程中发生异常");
                throw;
            }
        }
    }
}