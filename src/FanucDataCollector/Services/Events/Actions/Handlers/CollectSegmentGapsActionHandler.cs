using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Events.Attributes;
using FanucDataCollector.Services.SegmentProcessNs;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>信号①：读取缝隙 → 范围匹配 → 缓存 Ready 会话（未命中则报警语义由 FailureStrategy 决定）</summary>
    public class CollectSegmentGapsActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<CollectSegmentGapsActionHandler> _logger;

        public CollectSegmentGapsActionHandler(
            IServiceScopeFactory scopeFactory,
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<CollectSegmentGapsActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _hub = hub;
            _logger = logger;
        }

        public string Type => "CollectSegmentGaps";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<ISegmentProcessService>();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();

            var deviceName = ActionTemplateResolver.ResolveDeviceName(
                context, action, action.DeviceName, action.DeviceScope);

            long? libraryId = action.LibraryId;
            if (libraryId is null or <= 0
                && action.ExtensionData != null
                && action.ExtensionData.TryGetValue("libraryId", out var libEl)
                && libEl.TryGetInt64(out var lid))
            {
                libraryId = lid;
            }

            var workOrderId = context.WorkOrderId ?? ActionTemplateResolver.ResolveWorkOrderId(context, action);
            // 有暂存时也尽量绑 Active 工单，便于库内 WorkOrderAttribute 条件命中
            if (action.UseRuleProduct && (workOrderId is null or <= 0))
            {
                workOrderId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName?.Trim() ?? "", ct);
                if (workOrderId is > 0)
                {
                    context.WorkOrderId = workOrderId;
                    context.Vars["workOrderId"] = workOrderId.Value.ToString();
                    _logger.LogInformation(
                        "【规则动作】CollectSegmentGaps 自动绑定 Active 工单 Wo={Wo} Device={Device} RuleId={RuleId}",
                        workOrderId, deviceName, context.Rule.Id);
                }
            }

            var fromBag = (action.AttributesFrom ?? "").Trim();
            var useStaged = action.UseStagedFilters != false;
            var stagedNames = action.StagedFilterNames;
            IEnumerable<StagedFilterEntry>? external = null;
            if (useStaged)
            {
                var store = scope.ServiceProvider.GetService(typeof(IStagedFilterStore)) as IStagedFilterStore;
                external = store?.Resolve(deviceName?.Trim() ?? "", stagedNames, null, libraryId);
            }

            Dictionary<string, string>? overlay = null;
            if (!string.IsNullOrEmpty(fromBag)
                || context.MatchAttributes.Count > 0
                || context.StagedFilters.Count > 0
                || (external != null && external.Any())
                || (libraryId is > 0 && context.MatchAttributesByLibrary.ContainsKey(libraryId.Value)))
            {
                overlay = context.ResolveAttributesFrom(
                    string.IsNullOrEmpty(fromBag) ? "match" : fromBag,
                    sheetId: null,
                    libraryId: libraryId,
                    mergeStagedFilters: useStaged,
                    stagedFilterNames: stagedNames,
                    externalStaged: external);
            }

            // 底：已开工工单/产品属性；面：查表暂存（同名覆盖）
            Dictionary<string, string>? attrs = null;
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

            var result = await svc.CollectAsync(new SegmentProcessCollectRequest
            {
                DeviceName = deviceName?.Trim() ?? string.Empty,
                LibraryId = libraryId,
                WorkOrderId = workOrderId,
                ProductId = context.ProductId,
                Attributes = attrs,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} CollectSegmentGaps"
            }, ct);

            if (!result.Success)
            {
                var missDetail = FormatSegmentMiss(result);
                _logger.LogWarning(
                    "【规则动作】CollectSegmentGaps 失败 RuleId={RuleId} Device={Device} Library={Lib} Msg={Msg} Miss={Miss}",
                    context.Rule.Id, deviceName, libraryId, result.Message, missDetail);
                try
                {
                    // 优先用结果中已按条件键过滤的入参，避免主页展示整包工单属性
                    await ProcessMatchEventPublisher.PublishSegmentProcessAsync(
                        _hub, context, result, deviceName?.Trim() ?? context.DeviceName,
                        result.ResolvedAttributes ?? attrs, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "推送 segmentProcess.match（失败详情）失败");
                }
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(result.Message);
                return;
            }

            if (result.SessionId.HasValue)
                context.Vars["segmentSessionId"] = result.SessionId.Value.ToString();

            try
            {
                await ProcessMatchEventPublisher.PublishSegmentProcessAsync(
                    _hub, context, result, deviceName?.Trim() ?? context.DeviceName,
                    result.ResolvedAttributes ?? attrs, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "推送 segmentProcess.match 失败");
            }

            _logger.LogInformation(
                "【规则动作】CollectSegmentGaps 完成 RuleId={RuleId} Device={Device} Library={Lib} Session={Session} Segments={N}",
                context.Rule.Id, deviceName, libraryId, result.SessionId, result.Gaps.Count);
        }

        private static string FormatSegmentMiss(SegmentProcessCollectResult result)
        {
            var miss = (result.Matches ?? new List<SegmentProcessSegmentMatchDto>())
                .Where(m => !m.Matched)
                .Select(m => $"第{m.SegmentIndex}段 gap={m.Gap}：{m.Message ?? "未命中"}")
                .ToList();
            return miss.Count == 0 ? "(无分段明细)" : string.Join(" | ", miss);
        }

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
