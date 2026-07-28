using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>写设备信号（优先 signalConfigId，其次 addressType+address）。</summary>
    public class WriteSignalActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WriteSignalActionHandler> _logger;

        public WriteSignalActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<WriteSignalActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "WriteSignal";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var write = scope.ServiceProvider.GetRequiredService<IRobotWriteService>();

            string? addressType = action.AddressType;
            int? address = action.Address;
            var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;

            if (action.SignalConfigId.HasValue && action.SignalConfigId.Value > 0)
            {
                var sig = await db.SignalFanucConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == action.SignalConfigId.Value, ct);
                if (sig == null)
                {
                    _logger.LogWarning("【规则动作】WriteSignal 信号配置#{Id} 不存在", action.SignalConfigId);
                    return;
                }

                addressType = sig.AddressType;
                address = sig.Address;
                if (string.IsNullOrWhiteSpace(deviceName) ||
                    string.Equals(deviceName, context.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    // 信号表通常按设备名关联；若有 DeviceName 字段则用
                    var device = await db.DeviceConfigs.AsNoTracking()
                        .FirstOrDefaultAsync(d => d.Id == sig.DeviceConfigId, ct);
                    if (device != null)
                        deviceName = device.DeviceName;
                }
            }

            if (string.IsNullOrWhiteSpace(deviceName) ||
                string.IsNullOrWhiteSpace(addressType) ||
                !address.HasValue)
            {
                _logger.LogWarning("【规则动作】WriteSignal 缺少 device/address RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var item = new RobotWriteItemRequest
            {
                AddressType = addressType!,
                Address = address.Value,
                ClientTag = $"rule:{context.Rule.Id}"
            };

            if (action.BoolValue.HasValue)
            {
                item.BoolValue = action.BoolValue;
            }
            else
            {
                var num = ActionTemplateResolver.ResolveDouble(action.Value, context, action);
                if (!num.HasValue)
                {
                    _logger.LogWarning("【规则动作】WriteSignal 缺少 value/boolValue RuleId={RuleId}", context.Rule.Id);
                    return;
                }

                item.Value = num;
            }

            var result = await write.WriteBatchAsync(deviceName, new RobotWriteBatchRequest
            {
                Commands = new List<RobotWriteItemRequest> { item },
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} WriteSignal"
            }, ct);

            _logger.LogInformation(
                "【规则动作】WriteSignal Device={Device} {AddrType}[{Addr}] Success={Ok}",
                deviceName, addressType, address, result.Succeeded > 0);
        }
    }
}
