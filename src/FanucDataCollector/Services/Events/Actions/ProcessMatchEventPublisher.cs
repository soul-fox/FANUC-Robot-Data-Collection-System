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
            CancellationToken ct = default)
        {
            if (result?.Match == null || !result.Match.Matched) return;
            var evt = new RuleEventDto
            {
                Topic = "processSheet.match",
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
                    match = result.Match,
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
            CancellationToken ct = default)
        {
            if (result == null || !result.Success) return;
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
                    mode = "auto"
                },
                Timestamp = DateTime.UtcNow
            };
            await hub.Clients.All.ReceiveRuleEvent(evt);
        }
    }
}
