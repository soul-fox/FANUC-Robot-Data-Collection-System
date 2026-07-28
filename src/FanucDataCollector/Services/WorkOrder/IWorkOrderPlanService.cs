using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Services.WorkOrder
{
    public interface IWorkOrderPlanService
    {
        Task<List<WorkOrderPlanProfile>> ListProfilesAsync(
            long? lineId, long? stationId, string? kind, bool? enable, CancellationToken ct = default);

        Task<WorkOrderPlanProfile?> GetProfileAsync(long id, CancellationToken ct = default);

        Task<WorkOrderPlanProfile> CreateProfileAsync(UpsertPlanProfileRequest req, CancellationToken ct = default);

        Task<WorkOrderPlanProfile> UpdateProfileAsync(long id, UpsertPlanProfileRequest req, CancellationToken ct = default);

        Task DeleteProfileAsync(long id, CancellationToken ct = default);

        Task<WorkOrderPlanFilter> UpsertFilterAsync(long profileId, long? filterId, UpsertPlanFilterRequest req, CancellationToken ct = default);

        Task DeleteFilterAsync(long filterId, CancellationToken ct = default);

        Task<WorkOrderPlanSortKey> UpsertSortKeyAsync(long profileId, long? sortKeyId, UpsertPlanSortKeyRequest req, CancellationToken ct = default);

        Task DeleteSortKeyAsync(long sortKeyId, CancellationToken ct = default);

        /// <summary>解析工位可用规则：特定优先，否则产线/全局通用。</summary>
        Task<WorkOrderPlanProfile?> ResolveProfileAsync(long? lineId, long? stationId, CancellationToken ct = default);

        /// <summary>
        /// 按规则筛选并重算某范围工单的 queue_eligible / sort_order。
        /// stationId 有值时只处理该工位；否则按产线（或全部）重算各工位/无工位分组。
        /// </summary>
        Task<PlanRecalculateResult> RecalculateAsync(long? lineId, long? stationId, CancellationToken ct = default);

        /// <summary>收单/创建后：按工单所属产线+工位重算该分组。</summary>
        Task RecalculateForWorkOrderAsync(long workOrderId, CancellationToken ct = default);
    }

    public class UpsertPlanProfileRequest
    {
        public string Name { get; set; } = string.Empty;
        public string ProfileKind { get; set; } = "Template";
        public long? ParentProfileId { get; set; }
        public long? ProductionLineId { get; set; }
        public long? StationId { get; set; }
        public int Priority { get; set; }
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
    }

    public class UpsertPlanFilterRequest
    {
        public string FieldKey { get; set; } = string.Empty;
        public string Operator { get; set; } = "eq";
        public string ValueText { get; set; } = string.Empty;
        public int DisplayOrder { get; set; }
    }

    public class UpsertPlanSortKeyRequest
    {
        public string FieldKey { get; set; } = string.Empty;
        public string Direction { get; set; } = "asc";
        public int DisplayOrder { get; set; }
    }

    public class PlanRecalculateResult
    {
        public long? ProfileId { get; set; }
        public string? ProfileName { get; set; }
        public int Scanned { get; set; }
        public int Eligible { get; set; }
        public int Filtered { get; set; }
        public string Message { get; set; } = string.Empty;
    }
}
