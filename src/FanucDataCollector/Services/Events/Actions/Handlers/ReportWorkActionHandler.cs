using FanucDataCollector.Data;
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
                var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
                var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
                if (string.IsNullOrEmpty(deviceName))
                    deviceName = context.DeviceName;
                workOrderId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName, ct);
                if (workOrderId is > 0)
                {
                    context.WorkOrderId = workOrderId;
                    context.Vars["workOrderId"] = workOrderId.Value.ToString();
                    _logger.LogInformation(
                        "【规则动作】ReportWork 自动绑定 Active 工单 Wo={Wo} Device={Device} RuleId={RuleId}",
                        workOrderId, deviceName, context.Rule.Id);
                }
            }

            if (!workOrderId.HasValue || workOrderId.Value <= 0)
            {
                var msg =
                    "ReportWork：缺少工单 ID（请先开工，或配置 workOrderId / {{context.workOrderId}}；自动绑定需本设备存在 Active 工单）";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(msg);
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
            context.Vars["workOrderId"] = workOrderId.Value.ToString();
            _logger.LogInformation(
                "【规则动作】ReportWork 完成 RuleId={RuleId} WorkOrder={Wo} Msg={Msg}",
                context.Rule.Id, workOrderId, result.Message);
        }
    }
}
