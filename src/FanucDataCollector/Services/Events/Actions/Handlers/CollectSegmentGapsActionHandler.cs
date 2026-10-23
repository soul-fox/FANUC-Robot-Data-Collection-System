using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.SegmentProcessNs;
using Microsoft.AspNetCore.SignalR;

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
            if ((!workOrderId.HasValue || workOrderId.Value <= 0)
                && !context.ProductId.HasValue
                && context.MatchAttributes.Count == 0)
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
            else if (workOrderId is null or <= 0)
            {
                // 即使已有 MatchAttributes，也尽量补 Active 工单以便合并完整属性（如壁厚）
                workOrderId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName?.Trim() ?? "", ct);
                if (workOrderId is > 0)
                {
                    context.WorkOrderId = workOrderId;
                    context.Vars["workOrderId"] = workOrderId.Value.ToString();
                }
            }

            Dictionary<string, string>? attrs = context.MatchAttributes.Count > 0
                ? new Dictionary<string, string>(context.MatchAttributes, StringComparer.Ordinal)
                : null;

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
                _logger.LogWarning(
                    "【规则动作】CollectSegmentGaps 失败 RuleId={RuleId} Device={Device} Library={Lib} Msg={Msg}",
                    context.Rule.Id, deviceName, libraryId, result.Message);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(result.Message);
                return;
            }

            if (result.SessionId.HasValue)
                context.Vars["segmentSessionId"] = result.SessionId.Value.ToString();

            try
            {
                await ProcessMatchEventPublisher.PublishSegmentProcessAsync(
                    _hub, context, result, deviceName?.Trim() ?? context.DeviceName, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "推送 segmentProcess.match 失败");
            }

            _logger.LogInformation(
                "【规则动作】CollectSegmentGaps 完成 RuleId={RuleId} Device={Device} Library={Lib} Session={Session} Segments={N}",
                context.Rule.Id, deviceName, libraryId, result.SessionId, result.Gaps.Count);
        }
    }
}
