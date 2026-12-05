using FanucDataCollector.Services.Events.Attributes;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 按 mappings 读取设备信号，写入动作上下文 MatchAttributes（及 Vars）。
    /// mappings 必配：sourceKey=匹配键，signalConfigId=信号。
    /// </summary>
    public class ReadSignalsActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ReadSignalsActionHandler> _logger;

        public ReadSignalsActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<ReadSignalsActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "ReadSignals";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var mappings = action.Mappings?
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.SourceKey) && m.SignalConfigId is > 0)
                .ToList() ?? new List<WorkOrderWriteMappingItem>();

            if (mappings.Count == 0)
                throw new InvalidOperationException("ReadSignals：未配置 mappings（signalConfigId → sourceKey 必配）");

            var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;
            if (string.IsNullOrWhiteSpace(deviceName))
                throw new InvalidOperationException("ReadSignals：无法解析目标设备名");

            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;

            foreach (var m in mappings)
            {
                try
                {
                    var text = await DeviceSignalTextReader.ReadAsync(sp, deviceName!, m.SignalConfigId!.Value, ct);
                    var key = m.SourceKey.Trim();
                    context.MatchAttributes[key] = text ?? string.Empty;
                    context.PutBagValue(Attributes.ActionBagNames.Signals, key, text ?? string.Empty);
                    context.Vars[$"signal.{key}"] = text ?? string.Empty;
                }
                catch (Exception ex)
                {
                    var msg = $"ReadSignals：读取 {m.SourceKey}/#{m.SignalConfigId} 失败: {ex.Message}";
                    _logger.LogWarning(ex,
                        "【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                    throw new InvalidOperationException(msg, ex);
                }
            }

            _logger.LogInformation(
                "【规则动作】ReadSignals 完成 RuleId={RuleId} Device={Device} Count={Count}",
                context.Rule.Id, deviceName, mappings.Count);
        }
    }
}
