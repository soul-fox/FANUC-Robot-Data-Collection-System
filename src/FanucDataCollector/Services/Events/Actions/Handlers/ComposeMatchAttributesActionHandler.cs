using FanucDataCollector.Services.Events.Attributes;
using FanucDataCollector.Services.WorkOrder;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 合成匹配条件（通用 ComposeAttributes）：
    /// - 若配置 composeMappings：按映射显式写入 outputBag（默认 match）
    /// - 否则兼容旧行为：工单属性打底，MatchAttributes（通常来自 ReadSignals）同键覆盖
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
            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;
            var outputBag = string.IsNullOrWhiteSpace(action.OutputBag)
                ? ActionBagNames.Match
                : action.OutputBag.Trim();

            var composeMappings = AttributeMappingEngine.ReadMappings(action, "composeMappings");
            if (composeMappings.Count > 0)
            {
                if (string.Equals(outputBag, ActionBagNames.Match, StringComparison.OrdinalIgnoreCase))
                    context.MatchAttributes.Clear();
                else
                    context.GetOrCreateBag(outputBag).Clear();

                var n = await AttributeMappingEngine.ResolveAndApplyAsync(
                    context, composeMappings, outputBag, sp, ct);

                context.Vars["matchAttributeCount"] = context.MatchAttributes.Count.ToString();
                _logger.LogInformation(
                    "【规则动作】ComposeMatchAttributes(显式) RuleId={RuleId} Bag={Bag} Count={Count}",
                    context.Rule.Id, outputBag, n);
                return;
            }

            // —— 旧路径 ——
            var signalLayer = new Dictionary<string, string>(context.MatchAttributes, StringComparer.Ordinal);
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);

            var woId = ActionTemplateResolver.ResolveWorkOrderId(context, action);
            if (woId is > 0)
            {
                context.WorkOrderId = woId;
                var workOrders = sp.GetRequiredService<IWorkOrderManagementService>();
                foreach (var kv in await workOrders.GetAttributesAsync(woId.Value, ct))
                    merged[kv.Key] = kv.Value ?? "";
            }
            else
            {
                _logger.LogWarning(
                    "【规则动作】ComposeMatchAttributes 无 workOrderId，仅保留已读信号层 RuleId={RuleId}",
                    context.Rule.Id);
            }

            foreach (var kv in signalLayer)
                merged[kv.Key] = kv.Value;

            if (merged.Count == 0)
            {
                var msg = "ComposeMatchAttributes：合成结果为空（无工单属性且无已读信号）";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(msg);
                return;
            }

            context.MatchAttributes.Clear();
            foreach (var kv in merged)
                context.MatchAttributes[kv.Key] = kv.Value;

            context.Vars["matchAttributeCount"] = context.MatchAttributes.Count.ToString();
            _logger.LogInformation(
                "【规则动作】ComposeMatchAttributes 完成 RuleId={RuleId} Wo={Wo} Count={Count} SignalKeys={SignalKeys}",
                context.Rule.Id, woId, merged.Count, signalLayer.Count);
        }
    }
}
