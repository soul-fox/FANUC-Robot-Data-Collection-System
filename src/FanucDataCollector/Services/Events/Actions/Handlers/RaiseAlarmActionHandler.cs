using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using Microsoft.AspNetCore.SignalR;
using System.Text.Json;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>写入事件快照并推送报警/规则事件（轻量人工/逻辑报警）。</summary>
    public class RaiseAlarmActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<RaiseAlarmActionHandler> _logger;

        public RaiseAlarmActionHandler(
            IServiceScopeFactory scopeFactory,
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<RaiseAlarmActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _hub = hub;
            _logger = logger;
        }

        public string Type => "RaiseAlarm";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var message = ActionTemplateResolver.Resolve(action.Message, context, action)?.Trim();
            if (string.IsNullOrEmpty(message))
                message = $"规则触发报警 Rule#{context.Rule.Id}";

            // 与报警阈值 / 子前端列表统一：Critical|High|Medium|Low（旧 Warning → Medium）
            var severity = FanucDataCollector.Services.Monitoring.AlarmService.NormalizeSeverity(action.Severity)
                           ?? "Medium";

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var snapshotData = new Dictionary<string, object?>
            {
                ["Source"] = "TriggerRuleAction",
                ["RuleId"] = context.Rule.Id,
                ["DeviceName"] = context.DeviceName,
                ["SignalName"] = context.SignalName,
                ["Severity"] = severity,
                ["Message"] = message,
                ["WorkOrderId"] = context.WorkOrderId,
                ["ProductId"] = context.ProductId,
                ["AlarmTime"] = DateTime.UtcNow
            };

            var snapshot = new EventSnapshotEntity
            {
                SessionId = context.SessionId ?? string.Empty,
                DeviceType = "Unknown",
                SignalConfigId = context.Rule.SignalConfigId,
                SnapshotType = "Instant",
                EventType = "Alarm",
                TriggerSignalName = context.SignalName,
                StartTimestamp = DateTime.UtcNow,
                SnapshotData = JsonSerializer.Serialize(snapshotData),
                Description = message,
                ProductId = context.ProductId,
                CreatedAt = DateTime.UtcNow
            };

            await db.EventSnapshots.AddAsync(snapshot, ct);
            await db.SaveChangesAsync(ct);

            var alarmEvent = new AlarmEventDto
            {
                Id = snapshot.Id,
                DeviceName = context.DeviceName,
                SignalName = context.SignalName,
                CurrentValue = 0,
                Threshold = 0,
                Condition = "RuleAction",
                IsDynamic = false,
                AlarmTime = DateTime.UtcNow,
                SessionId = context.SessionId ?? string.Empty,
                Severity = severity,
                Description = message
            };

            await _hub.Clients.All.ReceiveAlarm(alarmEvent);
            await _hub.Clients.All.ReceiveRuleEvent(new RuleEventDto
            {
                Topic = "alarm.raised",
                RuleId = context.Rule.Id,
                DeviceName = context.DeviceName,
                SignalName = context.SignalName,
                Payload = new { snapshot.Id, severity, message },
                Timestamp = DateTime.UtcNow
            });

            _logger.LogWarning(
                "【规则动作】RaiseAlarm RuleId={RuleId} Severity={Severity} Msg={Msg}",
                context.Rule.Id, severity, message);
        }
    }
}
