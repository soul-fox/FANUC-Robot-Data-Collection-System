using FanucDataCollector.Services.WorkOrder;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 合成工艺匹配条件：工单属性为底，上下文中已有 MatchAttributes（通常来自 ReadSignals）同键覆盖。
    /// 结果：同键信号优先于工单。
    /// </summary>
    public class ComposeMatchAttributesActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ComposeMatchAttributesActionHandler> _logger;

        public ComposeMatchAttributesActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<ComposeMatchAttributesActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "ComposeMatchAttributes";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var signalLayer = new Dictionary<string, string>(context.MatchAttributes, StringComparer.Ordinal);

            var composed = new Dictionary<string, string>(StringComparer.Ordinal);
            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);

            if (workOrderId is > 0)
            {
                using var scope = _scopeFactory.CreateScope();
                var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();
                var woAttrs = await workOrders.GetAttributesAsync(workOrderId.Value, ct);
                foreach (var kv in woAttrs)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    composed[kv.Key.Trim()] = kv.Value?.Trim() ?? string.Empty;
                }
                context.WorkOrderId = workOrderId;
                context.Vars["workOrderId"] = workOrderId.Value.ToString();
            }
            else
            {
                _logger.LogWarning(
                    "【规则动作】ComposeMatchAttributes 无 workOrderId，仅保留已读信号层 RuleId={RuleId}",
                    context.Rule.Id);
            }

            // 信号优先
            foreach (var kv in signalLayer)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                composed[kv.Key.Trim()] = kv.Value ?? string.Empty;
            }

            if (composed.Count == 0)
            {
                var msg = "ComposeMatchAttributes：合成结果为空（无工单属性且无已读信号）";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(msg);
                return;
            }

            context.MatchAttributes.Clear();
            foreach (var kv in composed)
                context.MatchAttributes[kv.Key] = kv.Value;

            context.Vars["matchAttributeCount"] = composed.Count.ToString();
            _logger.LogInformation(
                "【规则动作】ComposeMatchAttributes 完成 RuleId={RuleId} Wo={Wo} Count={Count} SignalKeys={SignalKeys}",
                context.Rule.Id, workOrderId, composed.Count, signalLayer.Count);
        }
    }
}
