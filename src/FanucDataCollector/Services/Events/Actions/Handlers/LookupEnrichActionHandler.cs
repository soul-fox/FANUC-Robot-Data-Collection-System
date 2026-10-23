using FanucDataCollector.Data;
using FanucDataCollector.Services.Lookup;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 中间表补全：按配置从来源（工单 / 产品 / 当前匹配上下文）组装筛选字典，
    /// 唯一命中后把输出列写入当次 MatchAttributes（不回写工单/产品）。
    /// 是否执行由规则编排决定；建议放在开工/合成条件之后、DownloadProcessSheet / CollectSegmentGaps 之前。
    /// Extension：lookupTableId、attributeSource=WorkOrder|Product|Context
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

            var source = ResolveAttributeSource(action);
            Dictionary<string, string> input;
            try
            {
                input = await BuildInputAsync(context, action, source, ct);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "【规则动作】LookupEnrich 组装来源失败 RuleId={RuleId} Source={Source}",
                    context.Rule.Id, source);
                if (IsInterlock(action)) throw;
                return;
            }

            if (input.Count == 0)
            {
                var msg = source switch
                {
                    "WorkOrder" => "LookupEnrich：工单属性为空，无法查中间表",
                    "Product" => "LookupEnrich：产品属性为空，无法查中间表",
                    _ => "LookupEnrich：匹配上下文为空，无法查中间表"
                };
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (IsInterlock(action)) throw new InvalidOperationException(msg);
                return;
            }

            using var scope = _scopeFactory.CreateScope();
            var lookup = scope.ServiceProvider.GetRequiredService<ILookupTableService>();
            var result = await lookup.MatchUniqueAsync(tableId.Value, input, ct);

            if (!result.Success)
            {
                _logger.LogWarning(
                    "【规则动作】LookupEnrich 未补全 RuleId={RuleId} Table={Table} Source={Source} Msg={Msg} Hits={Hits}",
                    context.Rule.Id, tableId, source, result.Message, result.HitCount);
                if (IsInterlock(action))
                    throw new InvalidOperationException(result.Message);
                return;
            }

            foreach (var kv in result.Outputs)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                context.MatchAttributes[kv.Key] = kv.Value ?? "";
            }

            context.Vars["lookupTableId"] = tableId.Value.ToString();
            context.Vars["lookupRowId"] = result.RowId?.ToString() ?? "";
            context.Vars["lookupOutputCount"] = result.Outputs.Count.ToString();
            context.Vars["lookupAttributeSource"] = source;
            context.Vars["matchAttributeCount"] = context.MatchAttributes.Count.ToString();

            _logger.LogInformation(
                "【规则动作】LookupEnrich 完成 RuleId={RuleId} Table={Table} Source={Source} Row={Row} Outputs={N} MatchAttrs={M}",
                context.Rule.Id, tableId, source, result.RowId, result.Outputs.Count, context.MatchAttributes.Count);
        }

        /// <summary>
        /// WorkOrder：工单属性打底，已有 MatchAttributes（多为信号）同键覆盖。
        /// Product：产品属性打底，已有 MatchAttributes 同键覆盖。
        /// Context：仅用当前 MatchAttributes；若空则回退工单（兼容旧规则）。
        /// </summary>
        private async Task<Dictionary<string, string>> BuildInputAsync(
            TriggerActionContext context,
            TriggerRuleAction action,
            string source,
            CancellationToken ct)
        {
            var input = new Dictionary<string, string>(StringComparer.Ordinal);

            if (source == "WorkOrder")
            {
                var woId = ActionTemplateResolver.ResolveWorkOrderId(context, action);
                if (woId is not > 0)
                    throw new InvalidOperationException("LookupEnrich：来源=工单，但未解析到工单 Id");
                context.WorkOrderId = woId;
                using var scope = _scopeFactory.CreateScope();
                var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();
                foreach (var kv in await workOrders.GetAttributesAsync(woId.Value, ct))
                    Put(input, kv.Key, kv.Value);
                // 信号等已写入上下文的键覆盖工单（与 ComposeMatchAttributes 一致）
                foreach (var kv in context.MatchAttributes)
                    Put(input, kv.Key, kv.Value, overwrite: true);
                return input;
            }

            if (source == "Product")
            {
                if (context.ProductId is not > 0)
                    throw new InvalidOperationException("LookupEnrich：来源=产品，但上下文无 ProductId（请先 ResolveWorkIntake 等）");
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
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
                return input;
            }

            // Context：当前匹配字典；空则兼容旧行为回退工单
            foreach (var kv in context.MatchAttributes)
                Put(input, kv.Key, kv.Value);
            if (input.Count > 0) return input;

            var fallbackWo = ActionTemplateResolver.ResolveWorkOrderId(context, action);
            if (fallbackWo is > 0)
            {
                context.WorkOrderId = fallbackWo;
                using var scope = _scopeFactory.CreateScope();
                var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();
                foreach (var kv in await workOrders.GetAttributesAsync(fallbackWo.Value, ct))
                    Put(input, kv.Key, kv.Value);
            }
            return input;
        }

        private static void Put(Dictionary<string, string> dict, string? key, string? value, bool overwrite = false)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var k = key.Trim();
            if (!overwrite && dict.ContainsKey(k)) return;
            dict[k] = value?.Trim() ?? "";
        }

        private static string ResolveAttributeSource(TriggerRuleAction action)
        {
            if (action.ExtensionData != null
                && action.ExtensionData.TryGetValue("attributeSource", out var el)
                && el.ValueKind == JsonValueKind.String)
            {
                var raw = (el.GetString() ?? "").Trim();
                if (string.Equals(raw, "WorkOrder", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(raw, "WO", StringComparison.OrdinalIgnoreCase))
                    return "WorkOrder";
                if (string.Equals(raw, "Product", StringComparison.OrdinalIgnoreCase))
                    return "Product";
                if (string.Equals(raw, "Context", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(raw, "MatchAttributes", StringComparison.OrdinalIgnoreCase))
                    return "Context";
            }
            return "Context";
        }

        private static long? ResolveTableId(TriggerRuleAction action)
        {
            if (action.ExtensionData == null) return null;
            if (action.ExtensionData.TryGetValue("lookupTableId", out var el))
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var id)) return id;
                if (el.ValueKind == JsonValueKind.String
                    && long.TryParse(el.GetString(), out var id2)) return id2;
            }
            return null;
        }

        private static bool IsInterlock(TriggerRuleAction action) =>
            string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase);
    }
}
