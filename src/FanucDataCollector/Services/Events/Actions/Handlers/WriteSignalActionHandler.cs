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
            ResolvedWriteSignal? actionItemExtras = null;
            var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;

            if (action.SignalConfigId.HasValue && action.SignalConfigId.Value > 0)
            {
                var resolved = await ResolveWriteSignalAsync(db, action.SignalConfigId.Value, deviceName, ct);
                if (resolved == null)
                {
                    _logger.LogWarning(
                        "【规则动作】WriteSignal 信号#{Id} 在设备 {Device} 上不存在（请先选写入设备，再选该设备信号）",
                        action.SignalConfigId, deviceName);
                    return;
                }

                addressType = resolved.AddressType;
                address = resolved.Address;
                deviceName = resolved.DeviceName;
                actionItemExtras = resolved;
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
                DbNumber = actionItemExtras?.DbNumber,
                StartByte = actionItemExtras?.StartByte,
                Bit = actionItemExtras?.Bit,
                DataType = actionItemExtras?.DataType,
                AddressRaw = actionItemExtras?.AddressRaw,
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

        private sealed class ResolvedWriteSignal
        {
            public string DeviceName { get; init; } = string.Empty;
            public string AddressType { get; init; } = string.Empty;
            public int Address { get; init; }
            public int? DbNumber { get; init; }
            public int? StartByte { get; init; }
            public int? Bit { get; init; }
            public string? DataType { get; init; }
            public string? AddressRaw { get; init; }
        }

        /// <summary>
        /// 按写入设备类型查对应信号表。FANUC 与西门子 ID 各自自增，不能只按 Id 查一张表。
        /// </summary>
        private static async Task<ResolvedWriteSignal?> ResolveWriteSignalAsync(
            DeviceCollectionDbContext db, long signalConfigId, string? deviceName, CancellationToken ct)
        {
            var device = string.IsNullOrWhiteSpace(deviceName)
                ? null
                : await db.DeviceConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.DeviceName == deviceName, ct);
            var type = (device?.DeviceType ?? "").Trim().ToUpperInvariant();
            var isSiemens = type.Contains("SIEMENS") || type == "S7";

            if (device == null || !isSiemens)
            {
                var q = db.SignalFanucConfigs.AsNoTracking().Where(s => s.Id == signalConfigId);
                if (device != null) q = q.Where(s => s.DeviceConfigId == device.Id);
                var fanuc = await q.FirstOrDefaultAsync(ct);
                if (fanuc != null)
                {
                    var owner = device ?? await db.DeviceConfigs.AsNoTracking()
                        .FirstOrDefaultAsync(d => d.Id == fanuc.DeviceConfigId, ct);
                    if (owner == null) return null;
                    return new ResolvedWriteSignal
                    {
                        DeviceName = owner.DeviceName,
                        AddressType = fanuc.AddressType,
                        Address = fanuc.Address,
                        DataType = fanuc.DataType
                    };
                }
                if (device != null && !isSiemens) return null;
            }

            var sq = db.SignalSiemensConfigs.AsNoTracking().Where(s => s.Id == signalConfigId);
            if (device != null) sq = sq.Where(s => s.DeviceConfigId == device.Id);
            var siemens = await sq.FirstOrDefaultAsync(ct);
            if (siemens == null) return null;
            var siemensOwner = device ?? await db.DeviceConfigs.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == siemens.DeviceConfigId, ct);
            if (siemensOwner == null) return null;
            return new ResolvedWriteSignal
            {
                DeviceName = siemensOwner.DeviceName,
                AddressType = siemens.AddressType,
                Address = siemens.StartByte,
                DbNumber = siemens.DbNumber,
                StartByte = siemens.StartByte,
                Bit = siemens.Bit,
                DataType = siemens.DataType,
                AddressRaw = siemens.AddressRaw
            };
        }
    }
}
