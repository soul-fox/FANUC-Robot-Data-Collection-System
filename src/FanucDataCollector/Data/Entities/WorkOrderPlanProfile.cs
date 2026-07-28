namespace FanucDataCollector.Data.Entities
{
    /// <summary>
    /// 工单计划规则：筛选脏数据 + 多键排序。
    /// Template=通用；Specific=工位特定（子前端按工位区分时可覆盖通用）。
    /// </summary>
    public class WorkOrderPlanProfile
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>Template | Specific</summary>
        public string ProfileKind { get; set; } = "Template";
        public long? ParentProfileId { get; set; }
        public long? ProductionLineId { get; set; }
        /// <summary>Specific 必填</summary>
        public long? StationId { get; set; }
        public int Priority { get; set; }
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrderPlanProfile? ParentProfile { get; set; }
        public ProductionLine? ProductionLine { get; set; }
        public Station? Station { get; set; }
        public ICollection<WorkOrderPlanFilter> Filters { get; set; } = new List<WorkOrderPlanFilter>();
        public ICollection<WorkOrderPlanSortKey> SortKeys { get; set; } = new List<WorkOrderPlanSortKey>();
    }

    public class WorkOrderPlanFilter
    {
        public long Id { get; set; }
        public long ProfileId { get; set; }
        /// <summary>内置：orderNo/status/plannedQty/plannedStart/plannedEnd/productTypeId/createdAt；属性：attr:xxx</summary>
        public string FieldKey { get; set; } = string.Empty;
        public string Operator { get; set; } = "eq";
        public string ValueText { get; set; } = string.Empty;
        public int DisplayOrder { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrderPlanProfile Profile { get; set; } = null!;
    }

    public class WorkOrderPlanSortKey
    {
        public long Id { get; set; }
        public long ProfileId { get; set; }
        public string FieldKey { get; set; } = string.Empty;
        /// <summary>asc | desc</summary>
        public string Direction { get; set; } = "asc";
        public int DisplayOrder { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrderPlanProfile Profile { get; set; } = null!;
    }
}
