using System.Globalization;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 将子前端输入 / 匹配上下文 / 变量按映射写入下位设备。
    /// mappings：sourceKey=上下文键（子前端 bindKey），signalConfigId=目标信号。
    /// 未配齐信号的映射跳过，便于先搭动作后补地址；全部跳过时仅告警不抛错（Interlock 除外）。
    /// </summary>
    public class WriteContextToDeviceActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WriteContextToDeviceActionHandler> _logger;

        public WriteContextToDeviceActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<WriteContextToDeviceActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "WriteContextToDevice";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var mappings = action.Mappings?
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.SourceKey))
                .ToList() ?? new List<WorkOrderWriteMappingItem>();

            var ready = mappings
                .Where(m => m.SignalConfigId is > 0
                            || (!string.IsNullOrWhiteSpace(m.AddressType) && m.Address.HasValue))
                .ToList();

            if (ready.Count == 0)
            {
                _logger.LogInformation(
                    "【规则动作】WriteContextToDevice 无完整映射（可后配信号），跳过 RuleId={RuleId}",
                    context.Rule.Id);
                if (IsInterlock(action) && mappings.Count > 0)
                    throw new InvalidOperationException("WriteContextToDevice：映射尚未配置写入信号");
                return;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var write = scope.ServiceProvider.GetRequiredService<IRobotWriteService>();

            var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;

            var commands = new List<RobotWriteItemRequest>();
            foreach (var m in ready)
            {
                var key = m.SourceKey.Trim();
                if (!TryResolveContextValue(context, m.SourceType, key, out var raw) || string.IsNullOrWhiteSpace(raw))
                {
                    var msg = $"WriteContextToDevice：上下文缺少键「{key}」";
                    _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                    if (IsInterlock(action))
                        throw new InvalidOperationException(msg);
                    continue;
                }

                RobotWriteItemRequest item;
                if (m.SignalConfigId is > 0)
                {
                    var built = await BuildFromSignalAsync(db, m.SignalConfigId.Value, raw!, deviceName, ct);
                    if (built == null)
                    {
                        var msg = $"WriteContextToDevice：信号#{m.SignalConfigId} 无法写入值「{raw}」";
                        _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                        if (IsInterlock(action))
                            throw new InvalidOperationException(msg);
                        continue;
                    }
                    item = built.Value.Item;
                    if (string.IsNullOrWhiteSpace(action.DeviceName) && !string.IsNullOrWhiteSpace(built.Value.DeviceName))
                        deviceName = built.Value.DeviceName;
                }
                else
                {
                    if (!TryApplyValue(new RobotWriteItemRequest
                        {
                            AddressType = m.AddressType!.Trim(),
                            Address = m.Address!.Value,
                            ClientTag = $"ctx:{key}"
                        }, raw!, out item, out var err))
                    {
                        if (IsInterlock(action))
                            throw new InvalidOperationException($"WriteContextToDevice：{key} {err}");
                        continue;
                    }
                }

                item.ClientTag ??= $"ctx:{key}";
                commands.Add(item);
            }

            if (commands.Count == 0)
            {
                _logger.LogWarning("【规则动作】WriteContextToDevice 无有效写入项 RuleId={RuleId}", context.Rule.Id);
                return;
            }

            if (string.IsNullOrWhiteSpace(deviceName))
                throw new InvalidOperationException("WriteContextToDevice：无法解析目标设备名");

            var result = await write.WriteBatchAsync(deviceName!, new RobotWriteBatchRequest
            {
                Commands = commands,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} WriteContextToDevice"
            }, ct);

            if (!result.Success || result.Failed > 0)
            {
                var msg = $"WriteContextToDevice 写入失败 Device={deviceName} Ok={result.Succeeded} Fail={result.Failed}";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (IsInterlock(action))
                    throw new InvalidOperationException(msg);
                return;
            }

            _logger.LogInformation(
                "【规则动作】WriteContextToDevice 完成 RuleId={RuleId} Device={Device} Count={Count}",
                context.Rule.Id, deviceName, commands.Count);
        }

        private static bool TryResolveContextValue(
            TriggerActionContext context, string? sourceType, string key, out string? raw)
        {
            raw = null;
            var st = (sourceType ?? "Context").Trim();

            if (string.Equals(st, "Var", StringComparison.OrdinalIgnoreCase))
                return context.Vars.TryGetValue(key, out raw);

            // Context / MatchAttribute / Attribute：先匹配属性，再 Vars
            if (context.MatchAttributes.TryGetValue(key, out raw))
                return true;
            if (context.Vars.TryGetValue(key, out raw))
                return true;
            return false;
        }

        private static bool IsInterlock(TriggerRuleAction action) =>
            string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase);

        private static async Task<(RobotWriteItemRequest Item, string? DeviceName)?> BuildFromSignalAsync(
            DeviceCollectionDbContext db, long signalConfigId, string raw, string? preferredDeviceName, CancellationToken ct)
        {
            var preferred = string.IsNullOrWhiteSpace(preferredDeviceName)
                ? null
                : await db.DeviceConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.DeviceName == preferredDeviceName, ct);
            var type = (preferred?.DeviceType ?? "").Trim().ToUpperInvariant();
            var isSiemens = type.Contains("SIEMENS") || type == "S7";

            if (preferred == null || !isSiemens)
            {
                var q = db.SignalFanucConfigs.AsNoTracking().Where(s => s.Id == signalConfigId);
                if (preferred != null) q = q.Where(s => s.DeviceConfigId == preferred.Id);
                var fanuc = await q.FirstOrDefaultAsync(ct);
                if (fanuc != null)
                {
                    var device = preferred ?? await db.DeviceConfigs.AsNoTracking()
                        .FirstOrDefaultAsync(d => d.Id == fanuc.DeviceConfigId, ct);
                    if (!TryApplyValue(new RobotWriteItemRequest
                        {
                            AddressType = fanuc.AddressType,
                            Address = fanuc.Address,
                            DataType = fanuc.DataType,
                            ClientTag = fanuc.SignalName
                        }, raw, out var item, out _))
                        return null;
                    return (item, device?.DeviceName);
                }
                if (preferred != null) return null;
            }

            var sq = db.SignalSiemensConfigs.AsNoTracking().Where(s => s.Id == signalConfigId);
            if (preferred != null) sq = sq.Where(s => s.DeviceConfigId == preferred.Id);
            var siemens = await sq.FirstOrDefaultAsync(ct);
            if (siemens != null)
            {
                var device = preferred ?? await db.DeviceConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.Id == siemens.DeviceConfigId, ct);
                if (!TryApplyValue(new RobotWriteItemRequest
                    {
                        AddressType = siemens.AddressType,
                        Address = siemens.StartByte,
                        DbNumber = siemens.DbNumber,
                        StartByte = siemens.StartByte,
                        Bit = siemens.Bit,
                        DataType = siemens.DataType,
                        AddressRaw = siemens.AddressRaw,
                        ClientTag = siemens.SignalName
                    }, raw, out var item, out _))
                    return null;
                return (item, device?.DeviceName);
            }

            return null;
        }

        private static bool TryApplyValue(
            RobotWriteItemRequest req, string raw, out RobotWriteItemRequest item, out string error)
        {
            item = req;
            error = string.Empty;
            var value = raw.Trim();
            var dt = (req.DataType ?? string.Empty).Trim();
            var addr = (req.AddressType ?? string.Empty).Trim().ToUpperInvariant();
            var isBool = string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                         || addr is "DI" or "DO" or "UO";

            if (isBool)
            {
                if (bool.TryParse(value, out var b))
                {
                    item.BoolValue = b;
                    return true;
                }
                if (value is "1" or "0")
                {
                    item.BoolValue = value == "1";
                    return true;
                }
                error = $"布尔值无效: {value}";
                return false;
            }

            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                && !double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out num))
            {
                error = $"数值无效: {value}";
                return false;
            }

            item.Value = num;
            if (string.IsNullOrWhiteSpace(item.DataType) && addr is "DB" or "I" or "Q" or "M")
                item.DataType = "Real";
            return true;
        }
    }
}
