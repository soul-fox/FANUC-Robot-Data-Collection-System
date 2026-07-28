using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Services.WorkOrder
{
    public static class WorkOrderStatus
    {
        public const string Released = "Released";
        public const string Active = "Active";
        public const string Paused = "Paused";
        public const string Completed = "Completed";
        public const string Cancelled = "Cancelled";
    }

    public interface IWorkOrderManagementService
    {
        Task<Data.Entities.WorkOrder> CreateAsync(
            long workOrderTypeId,
            string orderNo,
            decimal plannedQty,
            long? productTypeId,
            long? productionLineId,
            long? stationId,
            DateTime? plannedStart,
            DateTime? plannedEnd,
            Dictionary<string, string>? attributes,
            CancellationToken ct = default);

        Task<Data.Entities.WorkOrder?> GetByIdAsync(long id, CancellationToken ct = default);
        Task<Dictionary<string, string>> GetAttributesAsync(long workOrderId, CancellationToken ct = default);
        Task SetAttributesAsync(long workOrderId, Dictionary<string, string> attributes, CancellationToken ct = default);
        Task UpdateStatusAsync(long workOrderId, string status, CancellationToken ct = default);
    }
}
