using FanucDataCollector.Data;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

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

        public EventTriggerEngine(
            IEventPublisher publisher,
            ILogger<EventTriggerEngine> logger,
            IServiceScopeFactory scopeFactory)
        {
            _logger = logger;
            _scopeFactory = scopeFactory;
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
                        DeviceName = deviceConfig.DeviceName,
                        SignalConfigId = ruleEntity.SignalConfigId,
                        SignalName = signalConfig.SignalName,
                        AddressType = signalConfig.AddressType,
                        Address = signalConfig.Address,
                        TriggerCondition = ruleEntity.TriggerCondition,
                        TriggerValue = ruleEntity.TriggerValue,
                        SessionTimeoutSeconds = ruleEntity.SessionTimeoutSeconds
                    };

                    _triggerRules[key] = triggerRule;
                }
                // 未来可以在这里扩展其他设备类型（如 SIEMENS_S7）
            }

            _logger.LogInformation("触发规则加载完成，共 {Count} 条", _triggerRules.Count);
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

            // 目前只支持 RisingEdge（上升沿）
            if (rule.TriggerCondition != "RisingEdge")
                return;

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

            // ==================== 上升沿触发 ====================
            //只有从false到true才触发（上升沿）
            if (!lastValue && currentValue)
            {
                // 启动新会话
                string sessionId = Guid.NewGuid().ToString("N");

                var session = new ProcessSession
                {
                    SessionId = sessionId,
                    DeviceName = signalEvent.DeviceName,
                    TriggerSignalName = signalEvent.SignalName,
                    StartTime = DateTime.UtcNow
                };

                _activeSessions[sessionId] = session;

                _logger.LogInformation(
                    "【会话启动】SessionId={SessionId}, Device={Device}, TriggerSignal={Signal}, Time={Time}",
                    sessionId, signalEvent.DeviceName, signalEvent.SignalName, DateTime.Now);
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
                    EndSession(sessionToEnd.SessionId, "SignalReturnedFalse");
                }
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
                                EndSession(session.SessionId, "Timeout");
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
        /// 结束会话
        /// </summary>
        private void EndSession(string sessionId, string reason)
        {
            if (_activeSessions.TryRemove(sessionId, out var session))
            {
                var duration = (DateTime.UtcNow - session.StartTime).TotalSeconds;

                _logger.LogInformation(
                    "【会话结束】SessionId={SessionId}, Device={Device}, TriggerSignal={Signal}, Duration={Duration:F1}s, Reason={Reason}",
                    sessionId, session.DeviceName, session.TriggerSignalName, duration, reason);
            }
        }

        public void Stop()
        {
            _cts?.Cancel();
            _logger.LogInformation("EventTriggerEngine 已停止");
        }
    }
}
