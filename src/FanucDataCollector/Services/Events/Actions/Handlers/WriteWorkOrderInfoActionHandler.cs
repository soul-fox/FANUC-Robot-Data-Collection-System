using System.Globalization;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Write;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 将工单固定字段 / 动态属性按映射写入设备。
    /// 映射必须配齐；缺映射、缺工单、缺源值或写入失败时按失败策略处理（缺配置一律视为失败）。
    /// 未显式指定 workOrderId 时：按触发设备关联工位自动取最近一张 Active 工单（兼容「页面开工 → 信号写入」）。
    /// </summary>
    public class WriteWorkOrderInfoActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WriteWorkOrderInfoActionHandler> _logger;

        public WriteWorkOrderInfoActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<WriteWorkOrderInfoActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "WriteWorkOrderInfo";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var mappings = action.Mappings?
                .Where(m => m != null)
                .ToList() ?? new List<WorkOrderWriteMappingItem>();

            if (mappings.Count == 0)
                throw Fail(action, "WriteWorkOrderInfo：未配置 mappings（工单信息写入映射必配）");

            foreach (var m in mappings)
            {
                if (string.IsNullOrWhiteSpace(m.SourceKey))
                    throw Fail(action, "WriteWorkOrderInfo：mappings 存在空的 sourceKey");
                if (!(m.SignalConfigId is > 0) &&
                    (string.IsNullOrWhiteSpace(m.AddressType) || !m.Address.HasValue))
                    throw Fail(action, $"WriteWorkOrderInfo：映射 {m.SourceKey} 缺少 signalConfigId（或 addressType+address）");
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();
            var write = scope.ServiceProvider.GetRequiredService<IRobotWriteService>();

            var deviceName = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;

            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);
            if (!workOrderId.HasValue || workOrderId.Value <= 0)
            {
                workOrderId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName, ct);
                if (!workOrderId.HasValue || workOrderId.Value <= 0)
                {
                    throw Fail(action,
                        "WriteWorkOrderInfo：缺少 workOrderId（请先在工单页开工，或配置解析入口/动作中指定；" +
                        "自动绑定需存在 Active 工单，且工单工位已关联本设备更佳）");
                }

                context.WorkOrderId = workOrderId;
                context.Vars["workOrderId"] = workOrderId.Value.ToString(CultureInfo.InvariantCulture);
                _logger.LogInformation(
                    "【规则动作】WriteWorkOrderInfo 自动绑定 Active 工单 Wo={Wo} Device={Device} RuleId={RuleId}",
                    workOrderId, deviceName, context.Rule.Id);
            }

            var wo = await db.WorkOrders.AsNoTracking()
                .FirstOrDefaultAsync(w => w.Id == workOrderId.Value, ct)
                ?? throw Fail(action, $"WriteWorkOrderInfo：工单#{workOrderId} 不存在");

            // 必须区分大小写：客户 JSON 常同时有「端1T」与「端1t」，OrdinalIgnoreCase 会在构造字典时直接抛重复键。
            // 精确键优先；ResolveAttributeValue 里对 Match/Vars 仍保留忽略大小写回退。
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in await workOrders.GetAttributesAsync(workOrderId.Value, ct))
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                attrs[kv.Key] = kv.Value ?? "";
            }

            var commands = new List<RobotWriteItemRequest>();
            foreach (var m in mappings)
            {
                var sourceType = NormalizeSourceType(m.SourceType);
                var key = m.SourceKey.Trim();
                string? raw = sourceType == "Field"
                    ? ResolveField(wo, key)
                    : ResolveAttributeValue(attrs, context, key);

                // 工单属性空/null：下位写 0（布尔也按 0），避免整条动作因个别空字段中断
                if (string.IsNullOrWhiteSpace(raw))
                {
                    raw = "0";
                    _logger.LogInformation(
                        "【规则动作】WriteWorkOrderInfo 源值空，按 0 下发 {Source}:{Key} Wo={Wo} RuleId={RuleId}",
                        sourceType, key, workOrderId, context.Rule.Id);
                }

                RobotWriteItemRequest item;

                if (m.SignalConfigId is > 0)
                {
                    var built = await BuildFromSignalAsync(db, m.SignalConfigId.Value, raw!, deviceName, ct);
                    if (built == null)
                        throw Fail(action, $"WriteWorkOrderInfo：信号配置#{m.SignalConfigId} 不属于写入设备「{deviceName}」，或无法将值「{raw}」转为可写类型");
                    item = built.Value.Item;
                    if (!string.IsNullOrWhiteSpace(built.Value.DeviceName))
                    {
                        if (!string.IsNullOrWhiteSpace(action.DeviceName)
                            && !string.Equals(built.Value.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                        {
                            throw Fail(action,
                                $"WriteWorkOrderInfo：信号#{m.SignalConfigId} 属于 {built.Value.DeviceName}，与写入设备 {deviceName} 不一致");
                        }
                        if (string.IsNullOrWhiteSpace(action.DeviceName))
                            deviceName = built.Value.DeviceName;
                    }
                }
                else
                {
                    if (!TryApplyValue(new RobotWriteItemRequest
                        {
                            AddressType = m.AddressType!.Trim(),
                            Address = m.Address!.Value,
                            ClientTag = $"wo:{key}"
                        }, raw!, out item, out var err))
                    {
                        throw Fail(action, $"WriteWorkOrderInfo：{sourceType}:{key} {err}");
                    }
                }

                item.ClientTag ??= $"wo:{key}";
                commands.Add(item);
            }

            if (string.IsNullOrWhiteSpace(deviceName))
                throw Fail(action, "WriteWorkOrderInfo：无法解析目标设备名");

            var result = await write.WriteBatchAsync(deviceName!, new RobotWriteBatchRequest
            {
                Commands = commands,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} WriteWorkOrderInfo Wo#{workOrderId}"
            }, ct);

            context.WorkOrderId = workOrderId;
            context.Vars["workOrderId"] = workOrderId.Value.ToString(CultureInfo.InvariantCulture);

            if (!result.Success || result.Failed > 0)
            {
                var msg = $"WriteWorkOrderInfo 写入失败 Device={deviceName} Ok={result.Succeeded} Fail={result.Failed}";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (IsInterlock(action))
                    throw new InvalidOperationException(msg);
                return;
            }

            _logger.LogInformation(
                "【规则动作】WriteWorkOrderInfo 完成 RuleId={RuleId} Device={Device} Wo={Wo} Count={Count}",
                context.Rule.Id, deviceName, workOrderId, commands.Count);
        }

        private InvalidOperationException Fail(TriggerRuleAction action, string message)
        {
            _logger.LogWarning("【规则动作】{Msg} Type={Type}", message, action.Type);
            return new InvalidOperationException(message);
        }

        private static bool IsInterlock(TriggerRuleAction action) =>
            string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase);

        private static string NormalizeSourceType(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (string.Equals(s, "Field", StringComparison.OrdinalIgnoreCase))
                return "Field";
            return "Attribute";
        }

        /// <summary>
        /// 属性取值顺序：工单/产品属性 → MatchAttributes → Vars（便于动作流中 LookupEnrich 补全后再写设备）。
        /// </summary>
        private static string? ResolveAttributeValue(
            Dictionary<string, string> woAttrs,
            TriggerActionContext context,
            string key)
        {
            if (woAttrs.TryGetValue(key, out var av) && !string.IsNullOrWhiteSpace(av))
                return av;

            if (context.MatchAttributes.TryGetValue(key, out var m) && !string.IsNullOrWhiteSpace(m))
                return m;
            var matchHit = context.MatchAttributes.FirstOrDefault(kv =>
                string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(matchHit.Key) && !string.IsNullOrWhiteSpace(matchHit.Value))
                return matchHit.Value;

            if (context.Vars.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v))
                return v;

            return null;
        }

        private static string? ResolveField(Data.Entities.WorkOrder wo, string key) =>
            key.Trim().ToLowerInvariant() switch
            {
                "id" or "workorderid" => wo.Id.ToString(CultureInfo.InvariantCulture),
                "orderno" => wo.OrderNo,
                "externalid" => wo.ExternalId,
                "status" => wo.Status,
                "sourcesystem" => wo.SourceSystem,
                "plannedqty" => wo.PlannedQty.ToString(CultureInfo.InvariantCulture),
                "completedqty" => wo.CompletedQty.ToString(CultureInfo.InvariantCulture),
                "producttypeid" => wo.ProductTypeId?.ToString(CultureInfo.InvariantCulture),
                "productionlineid" => wo.ProductionLineId?.ToString(CultureInfo.InvariantCulture),
                "stationid" => wo.StationId?.ToString(CultureInfo.InvariantCulture),
                _ => null
            };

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
                error = $"数值无效（设备寄存器需数字）: {value}";
                return false;
            }

            item.Value = num;
            if (string.IsNullOrWhiteSpace(item.DataType) && addr is "DB" or "I" or "Q" or "M")
                item.DataType = "Real";
            return true;
        }
    }
}
