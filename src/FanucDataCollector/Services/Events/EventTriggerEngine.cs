using FanucDataCollector.Data;
using FanucDataCollector.Services.TimeSeries;
using InfluxDB.Client;
using Microsoft.EntityFrameworkCore;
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

        private CancellationTokenSource? _cts;

        // 缓存触发规则（Key = DeviceName_SignalName）
        private readonly ConcurrentDictionary<string, TriggerRule> _triggerRules = new();

        // 当前活跃会话（Key = sessionId）
        private readonly ConcurrentDictionary<string, ProcessSession> _activeSessions = new();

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
            InfluxDB.Client.InfluxDBClient? inflxClient = null,
            InfluxDBOptions? influxOptions = null)
        {
            _logger = logger;
            _scopeFactory = scopeFactory;
            _influxClient = inflxClient;
            _influxOptions = influxOptions;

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

            //启动时从数据库加载触发规则
            await LoadTriggerRulesFromDatabaseAsync();

            //服务启动时恢复之前未结束的会话
            await RecoverRunningSessionsAsync();

            //启动事件监听任务
            _ = Task.Run(async () =>
            {
                _logger.LogInformation("EventTriggerEngine 已启动，开始监听信号变化事件...");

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
                        _logger.LogError(ex, "处理信号变化事件时发生异常");
                    }
                }
            }, _cts.Token);

            // 启动定时任务，清理过期会话
            _ = Task.Run(async () => await CheckTimeoutSessionsAsync(_cts.Token), _cts.Token);
        }

        /// <summary>
        /// 从数据库加载启用的触发规则，并缓存到内存中
        /// </summary>
        /// <returns></returns>
        private async Task LoadTriggerRulesFromDatabaseAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            // 查询启用的触发规则
            var ruleEntities = await dbContext.TriggerRules
                .Where(r => r.EnableTrigger)
                .ToListAsync();

            _triggerRules.Clear();

            foreach (var ruleEntity in ruleEntities)
            {
                // 根据 device_type + signal_config_id 去查对应的信号信息
                if (ruleEntity.DeviceType?.ToUpper() == "FANUC")
                {
                    //第一步：先查signal_fanucconfigs
                    var signalConfig = await dbContext.SignalFanucConfigs
                        .FirstOrDefaultAsync(s => s.Id == ruleEntity.SignalConfigId);

                    if (signalConfig == null) continue;

                    //第二步：根据device_config_id去查device_configs
                    var deviceConfig = await dbContext.DeviceConfigs
                        .FirstOrDefaultAsync(d => d.Id == signalConfig.DeviceConfigId);

                    if (deviceConfig == null) continue;

                    var key = $"{deviceConfig.DeviceName}_{signalConfig.SignalName}";

                    var triggerRule = new TriggerRule
                    {
                        Id = ruleEntity.Id,
                        DeviceType = deviceConfig.DeviceType,
                        DeviceName = deviceConfig.DeviceName,
                        SignalConfigId = ruleEntity.SignalConfigId,
                        SignalName = signalConfig.SignalName,
                        AddressType = signalConfig.AddressType,
                        Address = signalConfig.Address,
                        RulePurpose = ruleEntity.RulePurpose ?? "MainSession",
                        TriggerCondition = ruleEntity.TriggerCondition,
                        TriggerOperator = ruleEntity.TriggerOperator,
                        TriggerThreshold = ruleEntity.TriggerThreshold,
                        TriggerValue = ruleEntity.TriggerValue,
                        SessionTimeoutSeconds = ruleEntity.SessionTimeoutSeconds,
                        RecordSignals = ruleEntity.RecordSignals
                    };

                    _triggerRules[key] = triggerRule;
                }
                // 未来可以在这里扩展其他设备类型（如 SIEMENS_S7）
            }

            _logger.LogInformation("触发规则加载完成，共 {Count} 条", _triggerRules.Count);
        }


        /// <summary>
        /// 服务启动时恢复之前未结束的会话
        /// </summary>
        private async Task RecoverRunningSessionsAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var runningSessions = await dbContext.ProductionCycleSessions
                .Where(s => s.Status == "Running")
                .ToListAsync();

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
                    continue;
                }

                // 恢复到内存
                var session = new ProcessSession
                {
                    SessionId = entity.SessionId,
                    DeviceName = entity.DeviceName,
                    TriggerSignalName = entity.StartTriggerSignal ?? "",
                    StartTime = entity.StartTime
                };

                _activeSessions[entity.SessionId] = session;

                // 更新恢复次数
                entity.RecoveryCount += 1;
                entity.LastRecoveredTime = DateTime.UtcNow;
                dbContext.Update(entity);

                _logger.LogInformation(
                    "【会话恢复】SessionId={SessionId}, Device={Device}, 恢复次数={Count}",
                    entity.SessionId, entity.DeviceName, entity.RecoveryCount);
            }

            await dbContext.SaveChangesAsync();
            _logger.LogInformation("会话恢复完成，当前活跃会话数: {Count}", _activeSessions.Count);
        }

        /// <summary>
        /// 过程信号变化事件处理逻辑
        /// </summary>
        /// <param name="signalEvent">信号变化事件</param>
        /// <returns></returns>
        private async Task ProcessSignalChangedEventAsync(SignalChangedEvent signalEvent)
        {
            var key = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";

            if (!_triggerRules.TryGetValue(key, out var rule))
                return; // 该信号不是触发信号

            // 简化处理：只要当前值为 true，就认为触发（后续可优化为严格判断上升沿）
            bool currentValue = false;
            try
            {
                currentValue = Convert.ToBoolean(signalEvent.Value);
            }
            catch
            {
                return;
            }

            //获取上一次的值（如果没有记录，则默认为 false）
            bool lastValue = _lastTriggerValues.GetOrAdd(key, false);

            //更新当前值到缓存
            _lastTriggerValues[key] = currentValue;


            // ==================== 主会话触发（保持原有逻辑） ====================
            if(rule.RulePurpose == "MainSession" && rule.TriggerCondition == "RisingEdge")
            {
                // ==================== 上升沿触发 ====================
                //只有从false到true才触发（上升沿）
                if (!lastValue && currentValue)
                {
                    //检查该设备是否已有活跃会话
                    var existingSession = _activeSessions.Values
                        .FirstOrDefault(s => s.DeviceName == signalEvent.DeviceName);

                    if (existingSession == null)
                    {
                        // 启动新会话
                        await CreateNewSessionAsync(signalEvent, rule);
                    }
                }

                // ==================== 信号变回 false 时结束会话 ====================
                if (lastValue && !currentValue)
                {
                    // 找到该触发信号对应的活跃会话并结束
                    var sessionToEnd = _activeSessions.Values
                        .FirstOrDefault(s => s.DeviceName == signalEvent.DeviceName &&
                                             s.TriggerSignalName == signalEvent.SignalName);

                    if (sessionToEnd != null)
                    {
                        await EndSession(sessionToEnd.SessionId, "SignalReturnedFalse");
                    }
                }
            }

            // ==================== Recording Window 触发（保持原有逻辑） ====================
            if (rule.RulePurpose == "RecordingWindow")
            {
                _logger.LogInformation("【检测到 RecordingWindow 规则】Device={Device}, Signal={Signal}, 当前值={Value}",signalEvent.DeviceName, signalEvent.SignalName, currentValue);


                var windowKey = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";

                // 开始 Recording Window（上升沿）
                if (!lastValue && currentValue)
                {
                    // 检查是否已有正在进行的 Recording Window
                    if (_activeRecordingWindows.ContainsKey(windowKey))
                    {
                        _logger.LogWarning("设备 {Device} 的 Recording Window 已存在，跳过创建", signalEvent.DeviceName);
                        return;
                    }

                    await StartRecordingWindowAsync(signalEvent, rule);
                }

                // 结束 Recording Window（下降沿）
                if (lastValue && !currentValue)
                {
                    if (_activeRecordingWindows.TryGetValue(windowKey, out var window))
                    {
                        await EndRecordingWindowAsync(window);
                    }
                }
            }
        }


        /// <summary>
        /// 创建新会话（同时写入数据库）
        /// </summary>
        private async Task CreateNewSessionAsync(SignalChangedEvent signalEvent, TriggerRule rule)
        {
            string sessionId = Guid.NewGuid().ToString("N");

            var session = new ProcessSession
            {
                SessionId = sessionId,
                DeviceName = signalEvent.DeviceName,
                TriggerSignalName = signalEvent.SignalName,
                StartTime = DateTime.UtcNow
            };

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
                Description = $"由信号 {signalEvent.SignalName} 触发"
            };

            await dbContext.ProductionCycleSessions.AddAsync(entity);
            await dbContext.SaveChangesAsync();

            _logger.LogInformation(
                "【会话启动】SessionId={SessionId}, Device={Device}, TriggerSignal={Signal}, Time={Time}",
                sessionId, signalEvent.DeviceName, signalEvent.SignalName, DateTime.Now);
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
        }

        /// <summary>
        /// 正在进行的 Recording Window（内存中）
        /// </summary>
        public class RecordingWindow
        {
            public long SnapshotId { get; set; }           // 对应 event_snapshots.id
            public string SessionId { get; set; } = string.Empty;
            public string DeviceName { get; set; } = string.Empty;
            public string TriggerSignalName { get; set; } = string.Empty;
            public DateTime StartTime { get; set; }

            public List<long> RecordSignalConfigIds { get; set; } = new();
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

                    foreach (var session in _activeSessions.Values.ToList())
                    {
                        var ruleKey = $"{session.DeviceName}_{session.TriggerSignalName}";

                        if (_triggerRules.TryGetValue(ruleKey, out var rule))
                        {
                            var elapsedSeconds = (now - session.StartTime).TotalSeconds;

                            if (elapsedSeconds > rule.SessionTimeoutSeconds)
                            {
                                await EndSession(session.SessionId, "Timeout");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "检查超时会话时发生异常");
                }

                await Task.Delay(5000, cancellationToken); // 每5秒检查一次
            }
        }

        /// <summary>
        /// 开始 Recording Window（支持独立启动，不再强制依赖 MainSession）
        /// </summary>
        private async Task StartRecordingWindowAsync(SignalChangedEvent signalEvent, TriggerRule rule)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            // 查询当前是否有活跃主会话（可选关联）
            var activeSession = _activeSessions.Values
                .FirstOrDefault(s => s.DeviceName.Equals(signalEvent.DeviceName, StringComparison.OrdinalIgnoreCase));

            string sessionId = activeSession?.SessionId ?? string.Empty;

            // 在 event_snapshots 表中创建一条 Recording Window 记录
            var entity = new EventSnapshotEntity
            {
                SessionId = sessionId,                    // 如果没有主会话，这里就是空字符串
                DeviceType = rule.DeviceType ?? "Unknown",
                SignalConfigId = rule.SignalConfigId,
                SnapshotType = "RecordingWindow",
                EventType = "ProcessRecording",
                TriggerSignalName = signalEvent.SignalName,
                StartTimestamp = DateTime.UtcNow,
                Description = $"Recording Window triggered by {signalEvent.SignalName}"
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
                StartTime = DateTime.UtcNow
            };

            // ==================== 解析 record_signals ====================
            if (!string.IsNullOrWhiteSpace(rule.RecordSignals))
            {
                try
                {
                    window.RecordSignalConfigIds = System.Text.Json.JsonSerializer.Deserialize<List<long>>(rule.RecordSignals) ?? new List<long>();
                }
                catch
                {
                    _logger.LogWarning("解析 RecordSignals 失败，SnapshotId={SnapshotId}, RecordSignals={RecordSignals}", entity.Id, rule.RecordSignals);
                }
            }


            var windowKey = $"{signalEvent.DeviceName}_{signalEvent.SignalName}";
            _activeRecordingWindows[windowKey] = window;

            _logger.LogInformation(
                "【Recording Window 开始】SnapshotId={SnapshotId}, Device={Device}, TriggerSignal={Signal}, AssociatedSession={SessionId}",
                entity.Id, signalEvent.DeviceName, signalEvent.SignalName, sessionId == "" ? "无主会话" : sessionId);
        }

        /// <summary>
        /// 结束 Recording Window（完整版本：从 InfluxDB 查询数据并归档到 MySQL）
        /// </summary>
        private async Task EndRecordingWindowAsync(RecordingWindow window)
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

            try
            {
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

                // ==================== 执行 Flux 查询 ====================
                var queryApi = _influxClient.GetQueryApi();

                var fluxQuery = $@"
from(bucket: ""robot_data"")
  |> range(start: {window.StartTime:yyyy-MM-ddTHH:mm:ssZ}, stop: {endTime:yyyy-MM-ddTHH:mm:ssZ})
  |> filter(fn: (r) => r._measurement == ""robot_signal"")
  |> filter(fn: (r) => r.snapshot_id == ""{window.SnapshotId}"")
  |> keep(columns: [""_time"", ""device_name"", ""signal_name"", ""address_type"", ""_value"", ""is_alarm""])
  |> sort(columns: [""_time""])
";

                var org = _influxOptions?.Organization ?? "fanuc";
                var tables = await queryApi.QueryAsync(fluxQuery, org);


                foreach (var table in tables)
                {
                    foreach (var record in table.Records)
                    {
                        dataPoints.Add(new
                        {
                            Time = record.GetTime(),
                            SignalName = record.GetValueByKey("signal_name")?.ToString(),
                            AddressType = record.GetValueByKey("address_type")?.ToString(),
                            Value = record.GetValue(),
                            IsAlarm = record.GetValueByKey("is_alarm")?.ToString()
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
                    DataPoints = dataPoints   // 这里放真实数据
                };

                entity.SnapshotData = System.Text.Json.JsonSerializer.Serialize(snapshotData, new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "从 InfluxDB 查询 Recording Window 数据时发生异常，SnapshotId={SnapshotId}", window.SnapshotId);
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

            _logger.LogInformation(
                "【Recording Window 结束并归档】SnapshotId={SnapshotId}, Device={Device}, Duration={Duration}s, DataPoints={Count}",
                window.SnapshotId, window.DeviceName, entity.DurationSeconds,dataPoints.Count);
        }

        /// <summary>
        /// 结束会话
        /// </summary>
        private async Task EndSession(string sessionId, string reason)
        {
            if (_activeSessions.TryRemove(sessionId, out var session))
            {
                var duration = (DateTime.UtcNow - session.StartTime).TotalSeconds;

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

                _logger.LogInformation(
                    "【会话结束】SessionId={SessionId}, Device={Device}, TriggerSignal={Signal}, Duration={Duration:F1}s, Reason={Reason}",
                    sessionId, session.DeviceName, session.TriggerSignalName, duration, reason);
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

        public void Stop()
        {
            _cts?.Cancel();
            _logger.LogInformation("EventTriggerEngine 已停止");
        }
    }
}
