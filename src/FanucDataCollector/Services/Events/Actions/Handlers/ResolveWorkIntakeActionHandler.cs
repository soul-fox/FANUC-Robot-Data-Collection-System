using FanucDataCollector.Services.WorkIntake;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 按工单入口：信号原始值 → 产品匹配 → 设备范围工艺下发。
    /// 可显式指定 intakeProfileId；否则按规则信号/设备自动查找 DeviceSignal 入口。
    /// </summary>
    public class ResolveWorkIntakeActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ResolveWorkIntakeActionHandler> _logger;

        public ResolveWorkIntakeActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<ResolveWorkIntakeActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "ResolveWorkIntake";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var intake = scope.ServiceProvider.GetRequiredService<IWorkIntakeService>();

            long? profileId = action.IntakeProfileId;
            if (!profileId.HasValue || profileId.Value <= 0)
            {
                var found = await intake.FindDeviceSignalProfileAsync(
                    context.Rule.SignalConfigId,
                    context.DeviceName,
                    ct);
                profileId = found?.Id;
            }

            if (!profileId.HasValue || profileId.Value <= 0)
            {
                _logger.LogWarning(
                    "【规则动作】ResolveWorkIntake 未找到入口 RuleId={RuleId} Device={Device} SignalCfg={Signal}",
                    context.Rule.Id, context.DeviceName, context.Rule.SignalConfigId);
                return;
            }

            var raw = ActionTemplateResolver.Resolve(action.Value, context, action);
            if (string.IsNullOrWhiteSpace(raw))
                raw = context.SignalValue;

            // 入口若配置了「信号映射」，走从设备信号收单（无需导入映射），否则走原产品匹配
            var profile = await intake.GetAsync(profileId.Value, ct);
            var signalMapping = WorkIntakeSignalMappingParser.Parse(profile?.SignalMappingJson);
            if (profile != null
                && string.Equals(profile.ChannelType, "DeviceSignal", StringComparison.OrdinalIgnoreCase)
                && WorkIntakeSignalMappingParser.HasUsableMappings(signalMapping))
            {
                var receive = await intake.ReceiveFromDeviceSignalsAsync(new WorkIntakeReceiveFromSignalsRequest
                {
                    IntakeProfileId = profileId.Value,
                    AutoDownloadRecipe = action.DownloadRecipe,
                    Operator = action.Operator ?? "trigger_rule",
                    FailureStrategy = string.IsNullOrWhiteSpace(action.FailureStrategy) ? "AlarmOnly" : action.FailureStrategy,
                    TriggerRawValue = raw
                }, ct);

                if (receive.Receive?.WorkOrderId is > 0)
                {
                    context.WorkOrderId = receive.Receive.WorkOrderId;
                    context.Vars["workOrderId"] = receive.Receive.WorkOrderId.Value.ToString();
                }
                if (receive.Resolve?.ProductId is > 0)
                    context.ProductId = receive.Resolve.ProductId;
                if (!string.IsNullOrWhiteSpace(receive.DeviceScope))
                    context.Vars["deviceScope"] = receive.DeviceScope!;
                if (receive.DownloadTaskId.HasValue)
                    context.Vars["downloadTaskId"] = receive.DownloadTaskId.Value.ToString();
                context.Vars["intakeProfileId"] = profileId.Value.ToString();
                context.Vars["intakeMessage"] = receive.Message;

                _logger.LogInformation(
                    "【规则动作】ResolveWorkIntake(信号收单) RuleId={RuleId} Intake={Intake} Success={Ok} Wo={Wo} Task={Task}",
                    context.Rule.Id, profileId, receive.Success, receive.Receive?.WorkOrderId, receive.DownloadTaskId);

                if (!receive.Success &&
                    string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(receive.Message);
                }
                return;
            }

            var result = await intake.ResolveAsync(new WorkIntakeResolveRequest
            {
                IntakeProfileId = profileId.Value,
                RawValue = raw,
                Download = action.DownloadRecipe,
                TriggerSource = $"trigger_rule:{context.Rule.Id}",
                Operator = action.Operator ?? "trigger_rule",
                FailureStrategy = string.IsNullOrWhiteSpace(action.FailureStrategy) ? "AlarmOnly" : action.FailureStrategy,
                WorkOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action)
            }, ct);

            if (result.ProductId.HasValue)
                context.ProductId = result.ProductId;
            if (result.WorkOrderId.HasValue)
            {
                context.WorkOrderId = result.WorkOrderId;
                context.Vars["workOrderId"] = result.WorkOrderId.Value.ToString();
            }
            if (!string.IsNullOrWhiteSpace(result.TraceMode))
                context.Vars["traceMode"] = result.TraceMode;
            if (!string.IsNullOrWhiteSpace(result.DeviceScope))
                context.Vars["deviceScope"] = result.DeviceScope!;
            if (result.DownloadTaskId.HasValue)
                context.Vars["downloadTaskId"] = result.DownloadTaskId.Value.ToString();
            context.Vars["intakeProfileId"] = profileId.Value.ToString();
            context.Vars["intakeMessage"] = result.Message;

            _logger.LogInformation(
                "【规则动作】ResolveWorkIntake RuleId={RuleId} Intake={Intake} Success={Ok} Trace={Trace} Product={Product} Wo={Wo} Task={Task}",
                context.Rule.Id, profileId, result.Success, result.TraceMode, result.ProductId, result.WorkOrderId, result.DownloadTaskId);

            if (!result.Success &&
                string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(result.Message);
            }
        }
    }
}
