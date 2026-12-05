using System.Globalization;
using System.Text.Json;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Events.Actions;
using FanucDataCollector.Services.WorkOrder;
using FanucDataCollector.Services.Write;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Attributes
{
    /// <summary>解析 AttributeMapping 并从上下文各袋取值 / 写入。</summary>
    public static class AttributeMappingEngine
    {
        public static string ApplyEnum(string? raw, Dictionary<string, string>? map)
        {
            var v = (raw ?? "").Trim();
            if (map == null || map.Count == 0) return v;
            if (map.TryGetValue(v, out var hit)) return hit ?? "";
            // 大小写不敏感兜底
            foreach (var kv in map)
            {
                if (string.Equals(kv.Key, v, StringComparison.OrdinalIgnoreCase))
                    return kv.Value ?? "";
            }
            return v;
        }

        public static Task<Dictionary<string, string>> ResolveInputDictAsync(
            TriggerActionContext context,
            IReadOnlyList<AttributeMappingItem> mappings,
            IServiceProvider sp,
            CancellationToken ct)
            => ResolveInputDictAsync(context, mappings, sp, ct, diagnostics: null, preferredDeviceName: null);

        /// <summary>
        /// 组装查表/映射输入。来源取不到或值为空白时默认跳过（Const 固定值除外）；
        /// Required=true 则抛错。WorkOrder 会解析到设备「已开工 Active」工单属性。
        /// </summary>
        public static async Task<Dictionary<string, string>> ResolveInputDictAsync(
            TriggerActionContext context,
            IReadOnlyList<AttributeMappingItem> mappings,
            IServiceProvider sp,
            CancellationToken ct,
            List<string>? diagnostics,
            string? preferredDeviceName = null)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (mappings.Count == 0) return result;

            Dictionary<string, string>? woCache = null;
            Dictionary<string, string>? productCache = null;

            foreach (var m in mappings)
            {
                var source = (m.FromSource ?? "Match").Trim();
                var fromKey = (m.FromKey ?? "").Trim();
                var toKey = (m.ToKey ?? "").Trim();
                if (string.IsNullOrEmpty(toKey))
                    toKey = fromKey;
                if (string.IsNullOrEmpty(toKey))
                {
                    diagnostics?.Add($"跳过：未配置目标键（来源 {source}.{fromKey}）");
                    continue;
                }

                var label =
                    string.Equals(source, "SignalValue", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(source, "TriggerSignal", StringComparison.OrdinalIgnoreCase)
                        ? $"触发信号值 → {toKey}"
                        : string.Equals(source, "Const", StringComparison.OrdinalIgnoreCase)
                            ? $"固定值 → {toKey}"
                            : $"{source}.{fromKey} → {toKey}";

                var raw = await ResolveFromAsync(context, m, sp, () => woCache, c => woCache = c,
                    () => productCache, c => productCache = c, ct, preferredDeviceName);

                // Const 允许空串写入；其它来源：null / 空白均视为「没有有效值」
                var isConst = string.Equals(source, "Const", StringComparison.OrdinalIgnoreCase);
                var missing = raw == null || (!isConst && string.IsNullOrWhiteSpace(raw));
                if (missing)
                {
                    var reason = raw == null ? "取不到（键不存在/未读到/无已开工工单等）" : "值为空或仅空白";
                    if (m.Required)
                        throw new InvalidOperationException($"查表条件必填但{reason}：{label}");
                    diagnostics?.Add($"跳过（{reason}）：{label}");
                    continue;
                }

                result[toKey] = ApplyEnum(raw, m.EnumMap);
            }

            return result;
        }

        /// <summary>解析映射并写入各 toBag（Compose 用）。</summary>
        public static async Task<int> ResolveAndApplyAsync(
            TriggerActionContext context,
            IReadOnlyList<AttributeMappingItem> mappings,
            string defaultToBag,
            IServiceProvider sp,
            CancellationToken ct)
        {
            if (mappings.Count == 0) return 0;
            Dictionary<string, string>? woCache = null;
            Dictionary<string, string>? productCache = null;
            var n = 0;
            foreach (var m in mappings)
            {
                var toKey = (m.ToKey ?? "").Trim();
                if (string.IsNullOrEmpty(toKey))
                    toKey = (m.FromKey ?? "").Trim();
                if (string.IsNullOrEmpty(toKey)) continue;

                var raw = await ResolveFromAsync(context, m, sp, () => woCache, c => woCache = c,
                    () => productCache, c => productCache = c, ct, preferredDeviceName: null);
                if (raw == null || string.IsNullOrWhiteSpace(raw))
                {
                    if (m.Required)
                        throw new InvalidOperationException(
                            $"属性映射缺少必填来源：{m.FromSource}.{m.FromKey} → {toKey}");
                    continue;
                }

                var bag = string.IsNullOrWhiteSpace(m.ToBag) ? defaultToBag : m.ToBag.Trim();
                context.PutBagValue(bag, toKey, ApplyEnum(raw, m.EnumMap));
                n++;
            }
            return n;
        }

        /// <summary>
        /// 通俗输出绑定：中间表列 → 工艺筛选/分段筛选/子前端/设备信号/匹配键，并登记暂存。
        /// DeviceSignal 会经 IRobotWriteService 真下发到对应信号地址。
        /// </summary>
        public static async Task<int> ApplyOutputBindingsAsync(
            TriggerActionContext context,
            IReadOnlyDictionary<string, string> outputs,
            IReadOnlyList<LookupOutputBinding> bindings,
            IServiceProvider? sp = null,
            CancellationToken ct = default,
            string? fallbackDeviceName = null)
        {
            if (bindings == null || bindings.Count == 0) return 0;
            var n = 0;
            var subFrontend = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var b in bindings)
            {
                var fromCol = (b.FromColumn ?? "").Trim();
                if (string.IsNullOrEmpty(fromCol)) continue;
                if (!TryGetOutput(outputs, fromCol, out var raw))
                    continue;

                var value = ApplyEnum(raw, b.EnumMap);
                var purpose = (b.Purpose ?? "SheetCondition").Trim();
                var targetKey = (b.TargetKey ?? "").Trim();
                var stageName = (b.StageName ?? "").Trim();
                var bindKey = (b.BindKey ?? "").Trim();

                if (string.Equals(purpose, "SubFrontend", StringComparison.OrdinalIgnoreCase))
                {
                    var key = !string.IsNullOrEmpty(bindKey)
                        ? bindKey
                        : (!string.IsNullOrEmpty(stageName) ? stageName : fromCol);
                    context.PutBagValue(ActionBagNames.Match, key, value);
                    subFrontend[key] = value;
                    context.RegisterStagedFilter(new StagedFilterEntry
                    {
                        Name = !string.IsNullOrEmpty(stageName) ? stageName : key,
                        Purpose = "SubFrontend",
                        AttributeKey = key,
                        Value = value,
                        FromColumn = fromCol
                    });
                    n++;
                    continue;
                }

                if (string.Equals(purpose, "Match", StringComparison.OrdinalIgnoreCase))
                {
                    var key = !string.IsNullOrEmpty(stageName)
                        ? stageName
                        : (!string.IsNullOrEmpty(targetKey) ? targetKey : fromCol);
                    context.PutBagValue(ActionBagNames.Match, key, value);
                    context.RegisterStagedFilter(new StagedFilterEntry
                    {
                        Name = key,
                        Purpose = "Match",
                        AttributeKey = key,
                        Value = value,
                        FromColumn = fromCol
                    });
                    n++;
                    continue;
                }

                if (string.Equals(purpose, "DeviceSignal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(purpose, "Signal", StringComparison.OrdinalIgnoreCase))
                {
                    var key = !string.IsNullOrEmpty(stageName)
                        ? stageName
                        : (!string.IsNullOrEmpty(targetKey) ? targetKey : fromCol);
                    context.PutBagValue(ActionBagNames.Match, key, value);
                    context.PutBagValue(ActionBagNames.Signals, key, value);
                    context.RegisterStagedFilter(new StagedFilterEntry
                    {
                        Name = key,
                        Purpose = "DeviceSignal",
                        AttributeKey = key,
                        Value = value,
                        FromColumn = fromCol
                    });

                    if (sp != null && b.SignalConfigId is > 0)
                    {
                        var writeDevice = !string.IsNullOrWhiteSpace(b.DeviceName)
                            ? b.DeviceName.Trim()
                            : (!string.IsNullOrWhiteSpace(fallbackDeviceName)
                                ? fallbackDeviceName.Trim()
                                : null);
                        await WriteSignalAsync(context, new AttributeOutputRoute
                        {
                            Target = "Signal",
                            SignalConfigId = b.SignalConfigId,
                            DeviceName = writeDevice
                        }, value, sp, ct);
                    }

                    n++;
                    continue;
                }

                // SheetCondition / SheetParam / LibraryCondition
                var attrKey = !string.IsNullOrEmpty(targetKey) ? targetKey : fromCol;
                var name = !string.IsNullOrEmpty(stageName) ? stageName : attrKey;

                context.PutBagValue(ActionBagNames.Match, attrKey, value);
                if (!string.Equals(name, attrKey, StringComparison.OrdinalIgnoreCase))
                    context.PutBagValue(ActionBagNames.Match, name, value);

                long? sheetId = null;
                long? libraryId = null;
                if (string.Equals(purpose, "LibraryCondition", StringComparison.OrdinalIgnoreCase))
                {
                    if (b.LibraryId is > 0)
                    {
                        libraryId = b.LibraryId;
                        context.PutBagValue(ActionBagNames.Library(libraryId.Value), attrKey, value);
                        if (!string.Equals(name, attrKey, StringComparison.OrdinalIgnoreCase))
                            context.PutBagValue(ActionBagNames.Library(libraryId.Value), name, value);
                    }
                }
                else
                {
                    // SheetCondition / SheetParam / 默认当工艺表
                    if (b.SheetId is > 0)
                    {
                        sheetId = b.SheetId;
                        context.PutBagValue(ActionBagNames.Sheet(sheetId.Value), attrKey, value);
                        if (!string.Equals(name, attrKey, StringComparison.OrdinalIgnoreCase))
                            context.PutBagValue(ActionBagNames.Sheet(sheetId.Value), name, value);
                    }
                }

                context.RegisterStagedFilter(new StagedFilterEntry
                {
                    Name = name,
                    Purpose = purpose,
                    SheetId = sheetId,
                    LibraryId = libraryId,
                    AttributeKey = attrKey,
                    Value = value,
                    FromColumn = fromCol
                });
                n++;
            }

            if (subFrontend.Count > 0)
                context.Vars["lookupSubFrontendPending"] = System.Text.Json.JsonSerializer.Serialize(subFrontend);

            return n;
        }

        private static bool TryGetOutput(
            IReadOnlyDictionary<string, string> outputs,
            string fromKey,
            out string value)
        {
            if (outputs.TryGetValue(fromKey, out value!)) return true;
            var hit = outputs.FirstOrDefault(kv =>
                string.Equals(kv.Key, fromKey, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(hit.Key))
            {
                value = "";
                return false;
            }
            value = hit.Value;
            return true;
        }

        public static List<LookupOutputBinding> ReadOutputBindings(TriggerRuleAction action)
        {
            if (action.OutputBindings != null)
                return action.OutputBindings;

            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue("outputBindings", out var el)
                || el.ValueKind != JsonValueKind.Array)
                return new List<LookupOutputBinding>();

            try
            {
                return JsonSerializer.Deserialize<List<LookupOutputBinding>>(el.GetRawText(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? new List<LookupOutputBinding>();
            }
            catch
            {
                return new List<LookupOutputBinding>();
            }
        }

        public static void ApplyOutputMappings(
            TriggerActionContext context,
            IReadOnlyDictionary<string, string> sourceValues,
            IReadOnlyList<AttributeMappingItem> mappings)
        {
            if (mappings.Count == 0)
            {
                // 无显式映射：整袋写入 match
                foreach (var kv in sourceValues)
                    context.PutBagValue(ActionBagNames.Match, kv.Key, kv.Value);
                return;
            }

            foreach (var m in mappings)
            {
                var fromKey = (m.FromKey ?? "").Trim();
                if (string.IsNullOrEmpty(fromKey)) continue;
                if (!sourceValues.TryGetValue(fromKey, out var raw))
                {
                    var hit = sourceValues.FirstOrDefault(kv =>
                        string.Equals(kv.Key, fromKey, StringComparison.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(hit.Key))
                    {
                        if (m.Required)
                            throw new InvalidOperationException($"输出映射缺少键「{fromKey}」");
                        continue;
                    }
                    raw = hit.Value;
                }

                var toKey = string.IsNullOrWhiteSpace(m.ToKey) ? fromKey : m.ToKey.Trim();
                var bag = string.IsNullOrWhiteSpace(m.ToBag) ? ActionBagNames.Match : m.ToBag.Trim();
                context.PutBagValue(bag, toKey, ApplyEnum(raw, m.EnumMap));
            }
        }

        public static async Task ApplyOutputRoutesAsync(
            TriggerActionContext context,
            IReadOnlyDictionary<string, string> outputs,
            IReadOnlyList<AttributeOutputRoute> routes,
            IServiceProvider sp,
            CancellationToken ct)
        {
            foreach (var route in routes)
            {
                var target = (route.Target ?? "Match").Trim();
                var pairs = SelectRoutePairs(outputs, route);
                foreach (var (key, val) in pairs)
                {
                    var written = ApplyEnum(val, route.EnumMap);
                    if (string.Equals(target, "Match", StringComparison.OrdinalIgnoreCase))
                    {
                        context.PutBagValue(ActionBagNames.Match, key, written);
                    }
                    else if (string.Equals(target, "Sheet", StringComparison.OrdinalIgnoreCase)
                             && route.SheetId is > 0)
                    {
                        context.PutBagValue(ActionBagNames.Sheet(route.SheetId.Value), key, written);
                    }
                    else if (string.Equals(target, "Library", StringComparison.OrdinalIgnoreCase)
                             && route.LibraryId is > 0)
                    {
                        context.PutBagValue(ActionBagNames.Library(route.LibraryId.Value), key, written);
                    }
                    else if (string.Equals(target, "Signal", StringComparison.OrdinalIgnoreCase)
                             && route.SignalConfigId is > 0)
                    {
                        await WriteSignalAsync(context, route, written, sp, ct);
                    }
                }
            }
        }

        private static List<(string Key, string Value)> SelectRoutePairs(
            IReadOnlyDictionary<string, string> outputs,
            AttributeOutputRoute route)
        {
            var list = new List<(string, string)>();
            var fromKey = (route.FromKey ?? "").Trim();
            if (string.IsNullOrEmpty(fromKey))
            {
                foreach (var kv in outputs)
                {
                    // 全量路由：单键时可 ToKey 改名，多键保持原键
                    var key = outputs.Count == 1 && !string.IsNullOrWhiteSpace(route.ToKey)
                        ? route.ToKey!.Trim()
                        : kv.Key;
                    list.Add((key, kv.Value));
                }
                return list;
            }

            if (!outputs.TryGetValue(fromKey, out var v))
            {
                var hit = outputs.FirstOrDefault(kv =>
                    string.Equals(kv.Key, fromKey, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(hit.Key)) return list;
                v = hit.Value;
                fromKey = hit.Key;
            }

            var toKey = string.IsNullOrWhiteSpace(route.ToKey) ? fromKey : route.ToKey.Trim();
            list.Add((toKey, v ?? ""));
            return list;
        }

        private static async Task WriteSignalAsync(
            TriggerActionContext context,
            AttributeOutputRoute route,
            string value,
            IServiceProvider sp,
            CancellationToken ct)
        {
            var writeSvc = sp.GetService(typeof(IRobotWriteService)) as IRobotWriteService;
            var db = sp.GetService(typeof(DeviceCollectionDbContext)) as DeviceCollectionDbContext;
            if (writeSvc == null || db == null || route.SignalConfigId is not > 0) return;

            var deviceName = ActionTemplateResolver.Resolve(route.DeviceName, context)?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                deviceName = context.DeviceName;
            if (string.IsNullOrWhiteSpace(deviceName)) return;

            RobotWriteItemRequest? draft = null;
            var fanuc = await db.SignalFanucConfigs.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == route.SignalConfigId.Value, ct);
            if (fanuc != null)
            {
                draft = new RobotWriteItemRequest
                {
                    AddressType = fanuc.AddressType,
                    Address = fanuc.Address,
                    DataType = fanuc.DataType,
                    ClientTag = fanuc.SignalName
                };
            }
            else
            {
                var s7 = await db.SignalSiemensConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == route.SignalConfigId.Value, ct);
                if (s7 != null)
                {
                    draft = new RobotWriteItemRequest
                    {
                        AddressType = s7.AddressType,
                        Address = s7.StartByte,
                        DbNumber = s7.DbNumber,
                        StartByte = s7.StartByte,
                        Bit = s7.Bit,
                        DataType = s7.DataType,
                        AddressRaw = s7.AddressRaw,
                        ClientTag = s7.SignalName
                    };
                }
            }

            if (draft == null) return;

            var raw = (value ?? "").Trim();
            var dt = (draft.DataType ?? "").Trim();
            var addr = (draft.AddressType ?? "").Trim().ToUpperInvariant();
            var isBool = string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                         || addr is "DI" or "DO" or "UO";
            if (isBool)
            {
                if (bool.TryParse(raw, out var b)) draft.BoolValue = b;
                else if (raw is "1" or "0") draft.BoolValue = raw == "1";
                else return;
            }
            else
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                    && !double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out num))
                    return;
                draft.Value = num;
            }

            await writeSvc.WriteBatchAsync(deviceName, new RobotWriteBatchRequest
            {
                Operator = "lookup_enrich_route",
                Reason = $"Rule#{context.Rule.Id} LookupEnrich→Signal#{route.SignalConfigId}",
                Commands = new List<RobotWriteItemRequest> { draft }
            }, ct);
        }

        /// <summary>
        /// 按一条 AttributeMappingItem 解析来源值（工单/信号/Match/Var/Const…），供变换类动作（如 StringSplit）复用。
        /// </summary>
        public static async Task<string?> ResolveValueAsync(
            TriggerActionContext context,
            AttributeMappingItem mapping,
            IServiceProvider sp,
            CancellationToken ct,
            string? preferredDeviceName = null)
        {
            Dictionary<string, string>? woCache = null;
            Dictionary<string, string>? productCache = null;
            return await ResolveFromAsync(
                context, mapping, sp,
                () => woCache, c => woCache = c,
                () => productCache, c => productCache = c,
                ct, preferredDeviceName);
        }

        private static async Task<string?> ResolveFromAsync(
            TriggerActionContext context,
            AttributeMappingItem m,
            IServiceProvider sp,
            Func<Dictionary<string, string>?> getWo,
            Action<Dictionary<string, string>> setWo,
            Func<Dictionary<string, string>?> getProduct,
            Action<Dictionary<string, string>> setProduct,
            CancellationToken ct,
            string? preferredDeviceName = null)
        {
            var source = (m.FromSource ?? "Match").Trim();
            var key = (m.FromKey ?? "").Trim();

            if (string.Equals(source, "Const", StringComparison.OrdinalIgnoreCase))
                return m.ConstValue ?? "";

            if (string.Equals(source, "SignalValue", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "TriggerSignal", StringComparison.OrdinalIgnoreCase))
                return context.SignalValue;

            if (string.Equals(source, "Var", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(key)) return null;
                return context.Vars.TryGetValue(key, out var v) ? v : null;
            }

            if (string.Equals(source, "Match", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "Context", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(key)) return null;
                return context.TryGetBagValue(ActionBagNames.Match, key, out var v) ? v : null;
            }

            if (string.Equals(source, "Bag", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "LookupOutput", StringComparison.OrdinalIgnoreCase))
            {
                var bag = string.IsNullOrWhiteSpace(m.FromBag) ? ActionBagNames.Match : m.FromBag.Trim();
                if (string.IsNullOrEmpty(key)) return null;
                return context.TryGetBagValue(bag, key, out var v) ? v : null;
            }

            if (string.Equals(source, "Signal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "DeviceSignal", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(key)) return null;
                if (context.TryGetBagValue(ActionBagNames.Signals, key, out var sv)) return sv;
                if (context.TryGetBagValue(ActionBagNames.Match, key, out var mv)) return mv;

                try
                {
                    long? signalId = null;
                    if (key.StartsWith('#') && long.TryParse(key.AsSpan(1), out var sid) && sid > 0)
                        signalId = sid;

                    var deviceName = !string.IsNullOrWhiteSpace(preferredDeviceName)
                        ? preferredDeviceName.Trim()
                        : context.DeviceName;
                    if (signalId is not > 0)
                    {
                        var db = sp.GetService(typeof(DeviceCollectionDbContext)) as DeviceCollectionDbContext;
                        if (db != null && !string.IsNullOrWhiteSpace(deviceName))
                        {
                            var device = await db.DeviceConfigs.AsNoTracking()
                                .FirstOrDefaultAsync(d => d.DeviceName == deviceName, ct);
                            if (device != null)
                            {
                                var fanuc = await db.SignalFanucConfigs.AsNoTracking()
                                    .FirstOrDefaultAsync(s =>
                                        s.DeviceConfigId == device.Id && s.SignalName == key, ct);
                                if (fanuc != null) signalId = fanuc.Id;
                                else
                                {
                                    var s7 = await db.SignalSiemensConfigs.AsNoTracking()
                                        .FirstOrDefaultAsync(s =>
                                            s.DeviceConfigId == device.Id && s.SignalName == key, ct);
                                    if (s7 != null) signalId = s7.Id;
                                }
                            }
                        }
                    }

                    if (signalId is > 0 && !string.IsNullOrWhiteSpace(deviceName))
                        return await DeviceSignalTextReader.ReadAsync(sp, deviceName, signalId.Value, ct);
                }
                catch
                {
                    /* 读失败返回 null */
                }
                return null;
            }

            if (string.Equals(source, "WorkOrder", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "WO", StringComparison.OrdinalIgnoreCase))
            {
                var wo = getWo();
                if (wo == null)
                {
                    wo = await LoadWorkOrderAttrsAsync(context, sp, ct, preferredDeviceName);
                    setWo(wo);
                }
                if (string.IsNullOrEmpty(key)) return null;
                if (wo.TryGetValue(key, out var w)) return w;
                var hit = wo.FirstOrDefault(kv =>
                    string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
                return string.IsNullOrEmpty(hit.Key) ? null : hit.Value;
            }

            if (string.Equals(source, "Product", StringComparison.OrdinalIgnoreCase))
            {
                var prod = getProduct();
                if (prod == null)
                {
                    prod = await LoadProductAttrsAsync(context, sp, ct);
                    setProduct(prod);
                }
                if (string.IsNullOrEmpty(key)) return null;
                if (prod.TryGetValue(key, out var p)) return p;
                var hit = prod.FirstOrDefault(kv =>
                    string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
                return string.IsNullOrEmpty(hit.Key) ? null : hit.Value;
            }

            if (string.IsNullOrEmpty(key)) return null;
            return context.TryGetBagValue(ActionBagNames.Match, key, out var def) ? def : null;
        }

        /// <summary>
        /// 工单属性：优先上下文工单 Id；否则取设备工位上「已开工 Active」工单。
        /// </summary>
        private static async Task<Dictionary<string, string>> LoadWorkOrderAttrsAsync(
            TriggerActionContext context,
            IServiceProvider sp,
            CancellationToken ct,
            string? preferredDeviceName = null)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            var woId = ActionTemplateResolver.ResolveWorkOrderId(context, new TriggerRuleAction());
            if (woId is not > 0)
            {
                var db = sp.GetService(typeof(DeviceCollectionDbContext)) as DeviceCollectionDbContext;
                if (db != null)
                {
                    var deviceName = !string.IsNullOrWhiteSpace(preferredDeviceName)
                        ? preferredDeviceName.Trim()
                        : context.DeviceName;
                    woId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName, ct);
                }
            }
            if (woId is not > 0) return dict;
            context.WorkOrderId = woId;
            context.Vars["workOrderId"] = woId.Value.ToString();
            var workOrders = sp.GetService(typeof(IWorkOrderManagementService)) as IWorkOrderManagementService;
            if (workOrders == null) return dict;
            foreach (var kv in await workOrders.GetAttributesAsync(woId.Value, ct))
                dict[kv.Key] = kv.Value ?? "";
            return dict;
        }

        private static async Task<Dictionary<string, string>> LoadProductAttrsAsync(
            TriggerActionContext context, IServiceProvider sp, CancellationToken ct)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (context.ProductId is not > 0) return dict;
            var db = sp.GetService(typeof(DeviceCollectionDbContext)) as DeviceCollectionDbContext;
            if (db == null) return dict;
            var product = await db.Products.AsNoTracking()
                .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                .FirstOrDefaultAsync(p => p.Id == context.ProductId.Value, ct);
            if (product?.AttributeValues == null) return dict;
            foreach (var v in product.AttributeValues)
            {
                var k = v.AttributeDefinition?.AttributeKey?.Trim();
                if (string.IsNullOrEmpty(k)) continue;
                dict[k] = v.AttributeValue ?? "";
            }
            return dict;
        }

        public static List<AttributeMappingItem> ReadMappings(TriggerRuleAction action, string propertyName)
        {
            // 强类型属性优先（若已挂到 TriggerRuleAction）
            if (propertyName == "inputMappings" && action.InputMappings != null)
                return action.InputMappings;
            if (propertyName == "outputMappings" && action.OutputMappings != null)
                return action.OutputMappings;
            if (propertyName == "composeMappings" && action.ComposeMappings != null)
                return action.ComposeMappings;

            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue(propertyName, out var el)
                || el.ValueKind != JsonValueKind.Array)
                return new List<AttributeMappingItem>();

            try
            {
                return JsonSerializer.Deserialize<List<AttributeMappingItem>>(el.GetRawText(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? new List<AttributeMappingItem>();
            }
            catch
            {
                return new List<AttributeMappingItem>();
            }
        }

        public static List<AttributeOutputRoute> ReadRoutes(TriggerRuleAction action)
        {
            if (action.OutputRoutes != null)
                return action.OutputRoutes;

            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue("outputRoutes", out var el)
                || el.ValueKind != JsonValueKind.Array)
                return new List<AttributeOutputRoute>();

            try
            {
                return JsonSerializer.Deserialize<List<AttributeOutputRoute>>(el.GetRawText(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? new List<AttributeOutputRoute>();
            }
            catch
            {
                return new List<AttributeOutputRoute>();
            }
        }
    }
}
