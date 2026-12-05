using System.Globalization;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 按连续地址批量写信号：addressType[start … start+(count-1)*stride]。
    /// 起点可由 signalConfigId 解析，或显式 addressType + addressStart。
    /// </summary>
    public class WriteSignalRangeActionHandler : ITriggerActionHandler
    {
        /// <summary>连续写上限；底层 WriteBatch 会按 MaxCommandsPerBatch 自动拆批。</summary>
        private const int MaxCount = 512;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WriteSignalRangeActionHandler> _logger;

        public WriteSignalRangeActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<WriteSignalRangeActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "WriteSignalRange";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var write = scope.ServiceProvider.GetRequiredService<IRobotWriteService>();

            var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;

            string? addressType = action.AddressType;
            int? start = action.AddressStart ?? action.Address;
            int? dbNumber = action.DbNumber;
            string? dataType = action.DataType;
            int? bit = null;
            ResolvedStart? fromSignal = null;

            if (action.SignalConfigId is > 0)
            {
                fromSignal = await ResolveStartAsync(db, action.SignalConfigId.Value, deviceName, ct);
                if (fromSignal == null)
                {
                    throw new InvalidOperationException(
                        $"WriteSignalRange：信号#{action.SignalConfigId} 在设备 {deviceName} 上不存在");
                }

                addressType = fromSignal.AddressType;
                start = fromSignal.Address;
                deviceName = fromSignal.DeviceName;
                dbNumber = fromSignal.DbNumber;
                dataType = fromSignal.DataType;
                bit = fromSignal.Bit;
            }

            var count = action.AddressCount ?? 0;
            if (count < 1 || count > MaxCount)
                throw new InvalidOperationException($"WriteSignalRange：addressCount 须在 1–{MaxCount} 之间");

            if (string.IsNullOrWhiteSpace(deviceName) ||
                string.IsNullOrWhiteSpace(addressType) ||
                !start.HasValue)
            {
                throw new InvalidOperationException(
                    "WriteSignalRange：请配置写入设备，并选择起始信号或填写地址类型+起始地址");
            }

            var stride = action.AddressStride is > 0 ? action.AddressStride.Value : 1;
            var allowUnconfigured = action.AllowUnconfiguredAddresses != false;

            var valueTemplates = action.Values?
                .Where(v => v != null)
                .Select(v => v!)
                .ToList() ?? new List<string>();

            var commands = new List<RobotWriteItemRequest>(count);
            for (var i = 0; i < count; i++)
            {
                var addr = start.Value + i * stride;
                var item = new RobotWriteItemRequest
                {
                    AddressType = addressType!,
                    Address = addr,
                    DbNumber = dbNumber,
                    // S7：StartByte 与地址号同步递增；FANUC 忽略 StartByte
                    StartByte = dbNumber.HasValue || IsSiemensAddressType(addressType!) ? addr : null,
                    Bit = bit,
                    DataType = dataType,
                    ClientTag = $"rule:{context.Rule.Id}:range[{i}]"
                };

                var filled = FillValue(item, action, context, valueTemplates, i);
                if (!filled)
                {
                    throw new InvalidOperationException(
                        $"WriteSignalRange：第 {i + 1} 个地址缺少写入值（配 values 列表或统一 value/boolValue）");
                }

                commands.Add(item);
            }

            var result = await write.WriteBatchAsync(deviceName!, new RobotWriteBatchRequest
            {
                Commands = commands,
                AllowUnconfiguredAddresses = allowUnconfigured,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} WriteSignalRange {addressType}[{start}…×{count}]"
            }, ct);

            if (result.Failed > 0)
            {
                var firstErr = result.Results?.FirstOrDefault(r => !r.Success)?.Message;
                throw new InvalidOperationException(
                    $"WriteSignalRange：写入部分失败 Succeeded={result.Succeeded} Failed={result.Failed}" +
                    (string.IsNullOrWhiteSpace(firstErr) ? "" : $"；{firstErr}"));
            }

            _logger.LogInformation(
                "【规则动作】WriteSignalRange Device={Device} {AddrType}[{Start}…×{Count} stride={Stride}] Ok={Ok}",
                deviceName, addressType, start, count, stride, result.Succeeded);
        }

        private static bool FillValue(
            RobotWriteItemRequest item,
            TriggerRuleAction action,
            TriggerActionContext context,
            IReadOnlyList<string> valueTemplates,
            int index)
        {
            if (index < valueTemplates.Count)
            {
                var raw = ActionTemplateResolver.Resolve(valueTemplates[index], context, action)?.Trim();
                return ApplyRawValue(item, raw, action.BoolValue);
            }

            if (action.BoolValue.HasValue)
            {
                item.BoolValue = action.BoolValue;
                return true;
            }

            if (!string.IsNullOrWhiteSpace(action.Value))
            {
                var raw = ActionTemplateResolver.Resolve(action.Value, context, action)?.Trim();
                return ApplyRawValue(item, raw, null);
            }

            return false;
        }

        private static bool ApplyRawValue(RobotWriteItemRequest item, string? raw, bool? fallbackBool)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (fallbackBool.HasValue)
                {
                    item.BoolValue = fallbackBool;
                    return true;
                }
                return false;
            }

            if (bool.TryParse(raw, out var b))
            {
                item.BoolValue = b;
                return true;
            }

            if (string.Equals(raw, "1", StringComparison.Ordinal) ||
                string.Equals(raw, "0", StringComparison.Ordinal))
            {
                // 数值 0/1 仍按数值写，便于 R 寄存器；布尔地址由底层按类型解释
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n01))
                {
                    item.Value = n01;
                    return true;
                }
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
            {
                item.Value = num;
                return true;
            }

            item.TextValue = raw;
            return true;
        }

        /// <summary>S7 区类型（勿含 FANUC 的 DI/DO）。</summary>
        private static bool IsSiemensAddressType(string addressType)
        {
            var t = (addressType ?? "").Trim().ToUpperInvariant();
            return t is "DB" or "I" or "Q" or "M" or "AI" or "AQ";
        }

        private sealed class ResolvedStart
        {
            public string DeviceName { get; init; } = string.Empty;
            public string AddressType { get; init; } = string.Empty;
            public int Address { get; init; }
            public int? DbNumber { get; init; }
            public int? Bit { get; init; }
            public string? DataType { get; init; }
        }

        private static async Task<ResolvedStart?> ResolveStartAsync(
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
                    return new ResolvedStart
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
            return new ResolvedStart
            {
                DeviceName = siemensOwner.DeviceName,
                AddressType = siemens.AddressType,
                Address = siemens.StartByte,
                DbNumber = siemens.DbNumber,
                Bit = siemens.Bit,
                DataType = siemens.DataType
            };
        }
    }
}
