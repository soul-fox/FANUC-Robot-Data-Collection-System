using FanucDataCollector.Options;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    public class ReportWorkActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ReportWorkActionHandler> _logger;

        public ReportWorkActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<ReportWorkActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "ReportWork";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var modules = scope.ServiceProvider.GetRequiredService<IOptions<ModulesOptions>>().Value;
            if (!modules.WorkOrder)
            {
                _logger.LogInformation("【规则动作】WorkOrder 模块关闭，跳过 ReportWork RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);
            if (!workOrderId.HasValue || workOrderId.Value <= 0)
            {
                _logger.LogWarning("【规则动作】ReportWork 缺少 workOrderId RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var qty = ActionTemplateResolver.ResolveDecimal(action.Qty, context, action) ?? 1m;
            var execution = scope.ServiceProvider.GetRequiredService<IWorkExecutionService>();
            var result = await execution.ReportAsync(workOrderId.Value, new WorkReportRequest
            {
                Qty = qty,
                Complete = action.Complete,
                Operator = action.Operator ?? "trigger_rule",
                Remark = ActionTemplateResolver.Resolve(action.Remark, context, action)
            }, ct);

            context.WorkOrderId = workOrderId;
            _logger.LogInformation(
                "【规则动作】ReportWork 完成 RuleId={RuleId} WorkOrder={Wo} Msg={Msg}",
                context.Rule.Id, workOrderId, result.Message);
        }
    }
}
