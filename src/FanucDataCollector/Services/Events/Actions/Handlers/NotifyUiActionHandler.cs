using FanucDataCollector.Hubs;
using Microsoft.AspNetCore.SignalR;
using System.Text.Json;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>通过 SignalR 推送业务事件，驱动前端按 topic 刷新。</summary>
    public class NotifyUiActionHandler : ITriggerActionHandler
    {
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<NotifyUiActionHandler> _logger;

        public NotifyUiActionHandler(
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<NotifyUiActionHandler> logger)
        {
            _hub = hub;
            _logger = logger;
        }

        public string Type => "NotifyUi";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var topic = ActionTemplateResolver.Resolve(action.Topic, context, action)?.Trim();
            if (string.IsNullOrEmpty(topic))
            {
                _logger.LogWarning("【规则动作】NotifyUi 缺少 topic RuleId={RuleId}", context.Rule.Id);
                return;
            }

            object? payload = null;
            if (action.Payload.HasValue && action.Payload.Value.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
            {
                payload = JsonSerializer.Deserialize<object>(action.Payload.Value.GetRawText());
            }
            else
            {
                payload = new
                {
                    ruleId = context.Rule.Id,
                    deviceName = context.DeviceName,
                    signalName = context.SignalName,
                    productId = context.ProductId,
                    sessionId = context.SessionId,
                    workOrderId = context.WorkOrderId
                };
            }

            var evt = new RuleEventDto
            {
                Topic = topic,
                RuleId = context.Rule.Id,
                DeviceName = context.DeviceName,
                SignalName = context.SignalName,
                Payload = payload,
                Timestamp = DateTime.UtcNow
            };

            await _hub.Clients.All.ReceiveRuleEvent(evt);
            _logger.LogInformation(
                "【规则动作】NotifyUi Topic={Topic} RuleId={RuleId}",
                topic, context.Rule.Id);
        }
    }
}
