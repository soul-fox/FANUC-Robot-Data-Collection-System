using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Events.Attributes;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 按产品属性匹配「工艺参数表」并写入设备（新主路径，替代复杂配方下发）。
    /// </summary>
    public class DownloadProcessSheetActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<DownloadProcessSheetActionHandler> _logger;

        public DownloadProcessSheetActionHandler(
            IServiceScopeFactory scopeFactory,
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<DownloadProcessSheetActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _hub = hub;
            _logger = logger;
        }

        public string Type => "DownloadProcessSheet";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var sheets = scope.ServiceProvider.GetRequiredService<IProcessSheetService>();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();

            var deviceName = ActionTemplateResolver.ResolveDeviceName(
                context, action, action.DeviceName, action.DeviceScope);

            Dictionary<string, string>? attrs = null;
            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);

            // 有查表暂存时也要绑 Active 工单：工艺表大量条件是 WorkOrderAttribute，不能只靠暂存那几个键
            if (action.UseRuleProduct && (workOrderId is null or <= 0))
            {
                workOrderId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName, ct);
                if (workOrderId is > 0)
                {
                    context.WorkOrderId = workOrderId;
                    context.Vars["workOrderId"] = workOrderId.Value.ToString();
                    _logger.LogInformation(
                        "【规则动作】DownloadProcessSheet 自动绑定 Active 工单 Wo={Wo} Device={Device} RuleId={RuleId}",
                        workOrderId, deviceName, context.Rule.Id);
                }
            }

            var sheetId = action.SheetId
                ?? (action.ExtensionData != null
                    && action.ExtensionData.TryGetValue("sheetId", out var sheetEl)
                    && sheetEl.TryGetInt64(out var sid)
                        ? sid
                        : null);

            // 查表/匹配暂存（叠在工单属性之上，同名键以暂存为准）
            var fromBag = (action.AttributesFrom ?? "").Trim();
            var useStaged = action.UseStagedFilters != false;
            var stagedNames = action.StagedFilterNames;
            IEnumerable<StagedFilterEntry>? external = null;
            if (useStaged)
            {
                var store = scope.ServiceProvider.GetService(typeof(IStagedFilterStore)) as IStagedFilterStore;
                external = store?.Resolve(deviceName ?? "", stagedNames, sheetId, null);
            }

            Dictionary<string, string>? overlay = null;
            if (!string.IsNullOrEmpty(fromBag)
                || context.MatchAttributes.Count > 0
                || context.StagedFilters.Count > 0
                || (external != null && external.Any())
                || (sheetId is > 0 && context.MatchAttributesBySheet.ContainsKey(sheetId.Value)))
            {
                overlay = context.ResolveAttributesFrom(
                    string.IsNullOrEmpty(fromBag) ? "match" : fromBag,
                    sheetId,
                    libraryId: null,
                    mergeStagedFilters: useStaged,
                    stagedFilterNames: stagedNames,
                    externalStaged: external);
            }

            // 底：当前已开工工单（或产品）属性；面：查表/匹配暂存
            // 注意：工单侧可能同时存在仅大小写不同的同名键，不能用 Dictionary 拷贝构造（会抛 duplicate key）
            if (action.UseRuleProduct)
            {
                if (workOrderId is > 0)
                {
                    attrs = MergeAttrBag(null, await workOrders.GetAttributesAsync(workOrderId.Value, ct));
                }
                else if (context.ProductId.HasValue)
                {
                    var product = await db.Products.AsNoTracking()
                        .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                        .FirstOrDefaultAsync(p => p.Id == context.ProductId.Value, ct);
                    if (product != null)
                    {
                        attrs = MergeAttrBag(
                            null,
                            product.AttributeValues
                                .Where(v => v.AttributeDefinition != null)
                                .Select(v => new KeyValuePair<string, string>(
                                    v.AttributeDefinition!.AttributeKey,
                                    v.AttributeValue ?? "")));
                    }
                }
            }

            if (overlay != null && overlay.Count > 0)
                attrs = MergeAttrBag(attrs, overlay);

            if ((attrs == null || attrs.Count == 0) && action.ExtensionData != null
                && action.ExtensionData.TryGetValue("attributes", out var attrEl)
                && attrEl.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in attrEl.EnumerateObject())
                    attrs[p.Name] = p.Value.ToString();
            }

            if (attrs == null || attrs.Count == 0)
            {
                _logger.LogWarning(
                    "【规则动作】DownloadProcessSheet 无匹配属性，跳过 RuleId={RuleId} Device={Device} Wo={Wo} Product={Product}",
                    context.Rule.Id, deviceName, workOrderId, context.ProductId);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "DownloadProcessSheet：缺少可用于匹配的属性（请先开工且工单有属性，或配置解析入口/合成条件）");
                return;
            }

            _logger.LogInformation(
                "【规则动作】DownloadProcessSheet 匹配入参 RuleId={RuleId} Device={Device} Wo={Wo} Sheet={Sheet} AttrCount={Count} Attrs={Attrs}",
                context.Rule.Id,
                deviceName,
                workOrderId,
                sheetId,
                attrs.Count,
                string.Join("; ", attrs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")));

            var result = await sheets.DownloadAsync(new ProcessSheetMatchRequest
            {
                DeviceName = deviceName,
                SheetId = sheetId,
                Attributes = attrs,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} {context.DeviceName}/{context.SignalName}",
                AllowUnconfiguredAddresses = false
            }, ct);

            if (!result.Success)
            {
                var mismatchDetail = FormatUnmatched(result.Match);
                _logger.LogWarning(
                    "【规则动作】DownloadProcessSheet 失败 RuleId={RuleId} Device={Device} Msg={Msg} Attrs={Attrs} Unmatched={Unmatched}",
                    context.Rule.Id, deviceName, result.Message,
                    string.Join("; ", attrs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")),
                    mismatchDetail);
                try
                {
                    await ProcessMatchEventPublisher.PublishProcessSheetAsync(
                        _hub, context, result, deviceName, attrs, ct, sheetId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "推送 processSheet.match（失败详情）失败");
                }
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(result.Message ?? "工艺参数表下发失败");
                return;
            }

            try
            {
                await ProcessMatchEventPublisher.PublishProcessSheetAsync(
                    _hub, context, result, deviceName, attrs, ct, sheetId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "推送 processSheet.match 失败");
            }

            _logger.LogInformation(
                "【规则动作】DownloadProcessSheet 完成 RuleId={RuleId} Device={Device} Sheet={Sheet} Row={Row}",
                context.Rule.Id, deviceName, result.Match.SheetId, result.Match.RowId);
        }

        private static string FormatUnmatched(ProcessSheetMatchResult? match)
        {
            if (match?.UnmatchedConditions == null || match.UnmatchedConditions.Count == 0)
                return "(无明细)";
            string nearest;
            if (match.AttrOkRowId is > 0)
            {
                nearest =
                    $"属性已对上、仅信号挡住「{match.AttrOkSheetName}」排序#{match.AttrOkRowSortOrder}(行Id={match.AttrOkRowId}): ";
            }
            else if (!string.IsNullOrWhiteSpace(match.NearestSheetName))
            {
                nearest = match.NearestRowId is > 0
                    ? $"对照「{match.NearestSheetName}」排序#{match.NearestRowSortOrder}(行Id={match.NearestRowId}): "
                    : $"对照「{match.NearestSheetName}」行#{match.NearestRowSortOrder}: ";
            }
            else nearest = "";
            var parts = match.UnmatchedConditions.Select(m =>
            {
                var name = string.IsNullOrWhiteSpace(m.ColumnName) ? (m.AttributeKey ?? "条件") : m.ColumnName;
                var exp = m.Expected ?? "";
                var act = string.IsNullOrEmpty(m.Actual) ? "（无）" : m.Actual;
                var sb = $"{name}[{m.Reason}] 表行期望「{exp}」现场读数「{act}」";
                if (m.DriveSignalId is > 0)
                    sb += $"；驱动信号#{m.DriveSignalId}={m.DriveValue ?? "?"}(只选when分支)";
                if (string.Equals(m.SourceType, "Signal", StringComparison.OrdinalIgnoreCase)
                    && m.ResolvedSignalConfigId is > 0)
                    sb += $"；数据信号#{m.ResolvedSignalConfigId}（工单JSON不替代）";
                else if (!string.IsNullOrWhiteSpace(m.AttributeKey))
                    sb += $"；属性键「{m.AttributeKey}」";
                return sb;
            });
            return nearest + string.Join(" | ", parts);
        }

        /// <summary>忽略大小写合并属性；后写入覆盖先写入，避免 duplicate key。</summary>
        private static Dictionary<string, string> MergeAttrBag(
            Dictionary<string, string>? target,
            IEnumerable<KeyValuePair<string, string>>? source)
        {
            var dict = target ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (source == null) return dict;
            foreach (var kv in source)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                dict[kv.Key] = kv.Value ?? "";
            }
            return dict;
        }
    }
}
