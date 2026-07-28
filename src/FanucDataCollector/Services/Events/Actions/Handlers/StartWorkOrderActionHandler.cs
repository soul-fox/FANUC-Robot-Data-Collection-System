using FanucDataCollector.Options;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    public class StartWorkOrderActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<StartWorkOrderActionHandler> _logger;

        public StartWorkOrderActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<StartWorkOrderActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "StartWorkOrder";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var modules = scope.ServiceProvider.GetRequiredService<IOptions<ModulesOptions>>().Value;
            if (!modules.WorkOrder)
            {
                _logger.LogInformation("【规则动作】WorkOrder 模块关闭，跳过 StartWorkOrder RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);
            if (!workOrderId.HasValue || workOrderId.Value <= 0)
            {
                _logger.LogWarning("【规则动作】StartWorkOrder 缺少 workOrderId RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var execution = scope.ServiceProvider.GetRequiredService<IWorkExecutionService>();
            var result = await execution.StartAsync(workOrderId.Value, new WorkStartRequest
            {
                DownloadRecipe = action.DownloadRecipe,
                FailureStrategy = string.IsNullOrWhiteSpace(action.FailureStrategy) ? "AlarmOnly" : action.FailureStrategy,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} {context.DeviceName}/{context.SignalName}",
                TriggerSource = $"trigger_rule:{context.Rule.Id}"
            }, ct);

            context.WorkOrderId = workOrderId;
            context.Vars["workOrderId"] = workOrderId.Value.ToString();
            _logger.LogInformation(
                "【规则动作】StartWorkOrder 完成 RuleId={RuleId} WorkOrder={Wo} Msg={Msg}",
                context.Rule.Id, workOrderId, result.Message);
        }
    }
}
