namespace FanucDataCollector.Services.WorkOrder
{
    /// <summary>
    /// 收单成功后清理队列中未开工工单（Released → Cancelled，留痕不作物理删除）。
    /// </summary>
    public interface IWorkOrderQueueCleanupService
    {
        /// <summary>
        /// 在指定产线/工位范围内，将未开工 Released 工单作废；keepWorkOrderIds 本批保留。
        /// 若 line/station 皆空，则按 keep 工单自身的产线/工位分组清理。
        /// </summary>
        Task<int> CancelUnstartedAsync(
            long? productionLineId,
            long? stationId,
            IReadOnlyCollection<long> keepWorkOrderIds,
            string? @operator,
            string reason,
            CancellationToken ct = default);
    }
}
