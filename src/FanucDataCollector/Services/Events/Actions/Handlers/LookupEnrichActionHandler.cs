using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Events.Attributes;
using FanucDataCollector.Services.Lookup;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 中间表补全（通用 Enrich）：
    /// - inputMappings：明确工单/上下文/信号哪一键 → 中间表条件列
    /// - 兼容旧配置：attributeSource + filterKeys
    /// - outputBindings（推荐）：列 → 用途（工艺筛选/分段筛选/子前端/下位设备信号）+ 命名暂存
    /// - 兼容：outputMappings / outputRoutes / targetSheetId / targetLibraryId
    /// </summary>
    public class LookupEnrichActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<LookupEnrichActionHandler> _logger;

        public LookupEnrichActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<LookupEnrichActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "LookupEnrich";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var tableId = ResolveTableId(action);
            if (tableId is not > 0)
            {
                var msg = "LookupEnrich：未配置 lookupTableId（请选择中间表）";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (IsInterlock(action)) throw new InvalidOperationException(msg);
                return;
            }

            using var scope = _scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;

            Dictionary<string, string> input;
            List<string> inputNotes;
            try
            {
                (input, inputNotes) = await BuildInputAsync(context, action, sp, ct);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "【规则动作】LookupEnrich 组装筛选失败 RuleId={RuleId}", context.Rule.Id);
                if (IsInterlock(action)) throw;
                return;
            }

            if (input.Count == 0)
            {
                // 条件为空/null：正常跳过查表，不算失败（后续写信号等动作继续）
                _logger.LogInformation(
                    "【规则动作】LookupEnrich 查表条件为空，跳过查表 RuleId={RuleId} Notes={Notes}",
                    context.Rule.Id,
                    inputNotes.Count > 0 ? string.Join("；", inputNotes) : "无有效条件");
                return;
            }

            if (inputNotes.Count > 0)
            {
                _logger.LogDebug(
                    "【规则动作】LookupEnrich 部分条件已跳过 RuleId={RuleId} Kept={Kept} Notes={Notes}",
                    context.Rule.Id, input.Count, string.Join("；", inputNotes));
            }

            var lookup = sp.GetRequiredService<ILookupTableService>();
            var result = await lookup.MatchUniqueAsync(tableId.Value, input, ct);

            if (!result.Success)
            {
                _logger.LogWarning(
                    "【规则动作】LookupEnrich 未补全 RuleId={RuleId} Table={Table} Msg={Msg} Hits={Hits} Input={Input}",
                    context.Rule.Id, tableId, result.Message, result.HitCount,
                    string.Join(";", input.Select(kv => $"{kv.Key}={kv.Value}")));
                if (IsInterlock(action))
                    throw new InvalidOperationException(result.Message);
                return;
            }

            var outputs = result.Outputs ?? new Dictionary<string, string>();
            // 专属 lookup 袋，便于后续 Compose 引用
            foreach (var kv in outputs)
                context.PutBagValue(ActionBagNames.Lookup(tableId.Value), kv.Key, kv.Value);

            var bindings = AttributeMappingEngine.ReadOutputBindings(action);
            var bindingCount = 0;
            if (bindings.Count > 0)
            {
                bindingCount = await AttributeMappingEngine.ApplyOutputBindingsAsync(
                    context, outputs, bindings, sp, ct, action.DeviceName);
                await TryPushSubFrontendPendingAsync(context, sp, ct);
            }
            else
            {
                var outputMappings = AttributeMappingEngine.ReadMappings(action, "outputMappings");
                if (outputMappings.Count > 0)
                {
                    AttributeMappingEngine.ApplyOutputMappings(context, outputs, outputMappings);
                }
                else
                {
                    foreach (var kv in outputs)
                        context.PutBagValue(ActionBagNames.Match, kv.Key, kv.Value);
                }

                var routes = AttributeMappingEngine.ReadRoutes(action);
                var targetSheetId = action.TargetSheetId ?? ResolveExtLong(action, "targetSheetId")
                    ?? (action.SheetId is > 0 ? action.SheetId : null);
                var targetLibraryId = action.TargetLibraryId ?? ResolveExtLong(action, "targetLibraryId");
                if (targetSheetId is > 0
                    && !routes.Any(r => string.Equals(r.Target, "Sheet", StringComparison.OrdinalIgnoreCase)
                                        && r.SheetId == targetSheetId))
                {
                    routes.Add(new AttributeOutputRoute { Target = "Sheet", SheetId = targetSheetId });
                }
                if (targetLibraryId is > 0
                    && !routes.Any(r => string.Equals(r.Target, "Library", StringComparison.OrdinalIgnoreCase)
                                        && r.LibraryId == targetLibraryId))
                {
                    routes.Add(new AttributeOutputRoute { Target = "Library", LibraryId = targetLibraryId });
                }

                if (routes.Count > 0)
                    await AttributeMappingEngine.ApplyOutputRoutesAsync(context, outputs, routes, sp, ct);
            }

            // 写入设备级暂存，供其它动作流/规则串按名引用
            if (context.StagedFilters.Count > 0)
            {
                var store = sp.GetService(typeof(IStagedFilterStore)) as IStagedFilterStore;
                if (store != null)
                {
                    var device = context.DeviceName ?? "";
                    foreach (var s in context.StagedFilters)
                        store.Upsert(device, s);
                }
            }

            context.Vars["lookupTableId"] = tableId.Value.ToString();
            context.Vars["lookupRowId"] = result.RowId?.ToString() ?? "";
            context.Vars["lookupOutputCount"] = outputs.Count.ToString();
            context.Vars["lookupBindingCount"] = bindingCount.ToString();
            context.Vars["matchAttributeCount"] = context.MatchAttributes.Count.ToString();
            context.Vars["stagedFilterCount"] = context.StagedFilters.Count.ToString();

            _logger.LogInformation(
                "【规则动作】LookupEnrich 完成 RuleId={RuleId} Table={Table} Row={Row} Outputs={N} Bindings={B} Staged={S}",
                context.Rule.Id, tableId, result.RowId, outputs.Count, bindingCount, context.StagedFilters.Count);
        }

        private async Task TryPushSubFrontendPendingAsync(
            TriggerActionContext context, IServiceProvider sp, CancellationToken ct)
        {
            if (!context.Vars.TryGetValue("lookupSubFrontendPending", out var json)
                || string.IsNullOrWhiteSpace(json))
                return;
            context.Vars.Remove("lookupSubFrontendPending");
            try
            {
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (map == null || map.Count == 0) return;
                var hub = sp.GetService(typeof(IHubContext<DataCollectionHub, IDataCollectionClient>))
                    as IHubContext<DataCollectionHub, IDataCollectionClient>;
                if (hub == null) return;
                var items = map.Select(kv => new { key = kv.Key, value = kv.Value, target = "both" }).ToList();
                await hub.Clients.All.ReceiveRuleEvent(new RuleEventDto
                {
                    Topic = "subFrontend.context",
                    RuleId = context.Rule.Id,
                    DeviceName = context.DeviceName,
                    SignalName = context.SignalName,
                    Payload = new
                    {
                        values = items,
                        workOrderId = context.WorkOrderId,
                        productId = context.ProductId,
                        source = "lookup_enrich"
                    },
                    Timestamp = DateTime.UtcNow
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "【规则动作】LookupEnrich 推送子前端失败");
            }
        }

        private async Task<(Dictionary<string, string> Input, List<string> Notes)> BuildInputAsync(
            TriggerActionContext context,
            TriggerRuleAction action,
            IServiceProvider sp,
            CancellationToken ct)
        {
            var notes = new List<string>();
            var preferredDevice = ActionTemplateResolver.ResolveDeviceName(
                context, action, action.DeviceName, action.DeviceScope);

            var inputMappings = AttributeMappingEngine.ReadMappings(action, "inputMappings");
            if (inputMappings.Count > 0)
            {
                var resolved = await AttributeMappingEngine.ResolveInputDictAsync(
                    context, inputMappings, sp, ct, notes, preferredDevice);
                return (resolved, notes);
            }

            notes.Add("未配置 inputMappings，走旧版 attributeSource+filterKeys");

            // —— 兼容旧路径：attributeSource + filterKeys ——
            var source = ResolveAttributeSource(action);
            var input = new Dictionary<string, string>(StringComparer.Ordinal);
            var db = sp.GetRequiredService<DeviceCollectionDbContext>();

            if (source == "WorkOrder")
            {
                var woId = ActionTemplateResolver.ResolveWorkOrderId(context, action);
                if (woId is not > 0)
                    woId = await ActiveWorkOrderResolver.TryResolveAsync(db, preferredDevice, ct);
                if (woId is not > 0)
                {
                    notes.Add("无已开工 Active 工单，跳过工单属性");
                    return (input, notes);
                }
                context.WorkOrderId = woId;
                context.Vars["workOrderId"] = woId.Value.ToString();
                var workOrders = sp.GetRequiredService<IWorkOrderManagementService>();
                foreach (var kv in await workOrders.GetAttributesAsync(woId.Value, ct))
                    Put(input, kv.Key, kv.Value);
                foreach (var kv in context.MatchAttributes)
                    Put(input, kv.Key, kv.Value, overwrite: true);
            }
            else if (source == "Product")
            {
                if (context.ProductId is not > 0)
                {
                    notes.Add("上下文无 ProductId，跳过产品属性");
                    return (input, notes);
                }
                var product = await db.Products.AsNoTracking()
                    .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                    .FirstOrDefaultAsync(p => p.Id == context.ProductId.Value, ct);
                if (product == null)
                    throw new InvalidOperationException($"LookupEnrich：产品 #{context.ProductId} 不存在");
                foreach (var v in product.AttributeValues ?? Enumerable.Empty<Data.Entities.ProductAttributeValue>())
                {
                    var key = v.AttributeDefinition?.AttributeKey?.Trim();
                    if (string.IsNullOrEmpty(key)) continue;
                    Put(input, key, v.AttributeValue);
                }
                foreach (var kv in context.MatchAttributes)
                    Put(input, kv.Key, kv.Value, overwrite: true);
            }
            else
            {
                foreach (var kv in context.MatchAttributes)
                    Put(input, kv.Key, kv.Value);
                if (input.Count == 0)
                {
                    var fallbackWo = ActionTemplateResolver.ResolveWorkOrderId(context, action);
                    if (fallbackWo is not > 0)
                        fallbackWo = await ActiveWorkOrderResolver.TryResolveAsync(db, preferredDevice, ct);
                    if (fallbackWo is > 0)
                    {
                        context.WorkOrderId = fallbackWo;
                        context.Vars["workOrderId"] = fallbackWo.Value.ToString();
                        var workOrders = sp.GetRequiredService<IWorkOrderManagementService>();
                        foreach (var kv in await workOrders.GetAttributesAsync(fallbackWo.Value, ct))
                            Put(input, kv.Key, kv.Value);
                    }
                }
            }

            var filterKeys = ResolveFilterKeys(action);
            if (filterKeys.Count == 0)
            {
                // 去掉空白值，避免空串参与匹配
                var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in input)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value))
                    {
                        notes.Add($"跳过（值为空）：{source}.{kv.Key}");
                        continue;
                    }
                    cleaned[kv.Key] = kv.Value.Trim();
                }
                return (cleaned, notes);
            }

            var filtered = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in filterKeys)
            {
                string? v = null;
                string? hitKey = null;
                if (input.TryGetValue(key, out var exact))
                {
                    v = exact;
                    hitKey = key;
                }
                else
                {
                    var hit = input.FirstOrDefault(kv =>
                        string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrEmpty(hit.Key))
                    {
                        v = hit.Value;
                        hitKey = hit.Key;
                    }
                }

                if (hitKey == null)
                {
                    notes.Add($"跳过（取不到）：{source}.{key}");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(v))
                {
                    notes.Add($"跳过（值为空）：{source}.{hitKey}");
                    continue;
                }
                filtered[hitKey] = v.Trim();
            }
            return (filtered, notes);
        }

        private static void Put(Dictionary<string, string> dict, string? key, string? value, bool overwrite = false)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var k = key.Trim();
            if (!overwrite && dict.ContainsKey(k)) return;
            dict[k] = value?.Trim() ?? "";
        }

        private static List<string> ResolveFilterKeys(TriggerRuleAction action)
        {
            if (action.FilterKeys != null && action.FilterKeys.Count > 0)
                return action.FilterKeys.Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => k.Trim()).Distinct(StringComparer.Ordinal).ToList();

            var list = new List<string>();
            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue("filterKeys", out var el))
                return list;

            if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                {
                    var s = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
                }
            }
            else if (el.ValueKind == JsonValueKind.String)
            {
                foreach (var part in (el.GetString() ?? "").Split(new[] { ',', ';', '\n' },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    var s = part.Trim();
                    if (s.Length > 0) list.Add(s);
                }
            }
            return list.Distinct(StringComparer.Ordinal).ToList();
        }

        private static string ResolveAttributeSource(TriggerRuleAction action)
        {
            var raw = (action.AttributeSource ?? "").Trim();
            if (string.IsNullOrEmpty(raw)
                && action.ExtensionData != null
                && action.ExtensionData.TryGetValue("attributeSource", out var el)
                && el.ValueKind == JsonValueKind.String)
                raw = (el.GetString() ?? "").Trim();

            if (string.Equals(raw, "WorkOrder", StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, "WO", StringComparison.OrdinalIgnoreCase))
                return "WorkOrder";
            if (string.Equals(raw, "Product", StringComparison.OrdinalIgnoreCase))
                return "Product";
            return "Context";
        }

        private static long? ResolveTableId(TriggerRuleAction action)
        {
            if (action.LookupTableId is > 0) return action.LookupTableId;
            return ResolveExtLong(action, "lookupTableId");
        }

        private static long? ResolveExtLong(TriggerRuleAction action, string key)
        {
            if (action.ExtensionData == null
                || !action.ExtensionData.TryGetValue(key, out var el))
                return null;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var id)) return id;
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out var id2)) return id2;
            return null;
        }

        private static bool IsInterlock(TriggerRuleAction action) =>
            string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase);
    }
}
