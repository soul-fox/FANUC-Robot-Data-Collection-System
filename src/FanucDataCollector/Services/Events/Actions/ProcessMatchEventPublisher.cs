using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.SegmentProcessNs;
using Microsoft.AspNetCore.SignalR;

namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>将工艺/分段匹配结果推到主前端与子前端（topic=processSheet.match / segmentProcess.match）</summary>
    public static class ProcessMatchEventPublisher
    {
        public static async Task PublishProcessSheetAsync(
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            TriggerActionContext context,
            ProcessSheetDownloadResult result,
            string deviceName,
            IReadOnlyDictionary<string, string>? matchAttributes = null,
            CancellationToken ct = default,
            long? requestedSheetId = null)
        {
            if (result == null) return;
            // 未命中也要推：子前端绑定表控件靠 sheetId 分桶显示「未匹配」底色
            var sheetId = result.Match?.SheetId
                ?? requestedSheetId
                ?? result.Match?.NearestSheetId;
            var evt = new RuleEventDto
            {
                Topic = "processSheet.match",
                RuleId = context.Rule.Id,
                DeviceName = deviceName,
                SignalName = context.SignalName,
                Payload = new
                {
                    success = result.Success,
                    message = result.Message ?? result.Match?.Message,
                    deviceName,
                    workOrderId = context.WorkOrderId,
                    productId = context.ProductId,
                    sheetId,
                    match = result.Match,
                    attributes = matchAttributes,
                    mode = "auto"
                },
                Timestamp = DateTime.UtcNow
            };
            await hub.Clients.All.ReceiveRuleEvent(evt);
        }

        public static async Task PublishSegmentProcessAsync(
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            TriggerActionContext context,
            SegmentProcessCollectResult result,
            string deviceName,
            IReadOnlyDictionary<string, string>? matchAttributes = null,
            CancellationToken ct = default)
        {
            if (result == null) return;
            var attrs = matchAttributes ?? result.ResolvedAttributes;
            var evt = new RuleEventDto
            {
                Topic = "segmentProcess.match",
                RuleId = context.Rule.Id,
                DeviceName = deviceName,
                SignalName = context.SignalName,
                Payload = new
                {
                    success = result.Success,
                    message = result.Message,
                    deviceName,
                    workOrderId = context.WorkOrderId,
                    productId = context.ProductId,
                    libraryId = result.LibraryId,
                    sessionId = result.SessionId,
                    gaps = result.Gaps,
                    matches = result.Matches,
                    // 命中后组合写入清单（地址 + 值），供监控页展示
                    composedCommands = result.ComposedCommands,
                    attributes = attrs,
                    resolvedAttributes = result.ResolvedAttributes,
                    mode = "auto"
                },
                Timestamp = DateTime.UtcNow
            };
            await hub.Clients.All.ReceiveRuleEvent(evt);
        }
    }
}
