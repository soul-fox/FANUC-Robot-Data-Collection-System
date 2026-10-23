namespace FanucDataCollector.Data.Entities
{
    public class WorkOrder
    {
        public long Id { get; set; }
        public long WorkOrderTypeId { get; set; }
        /// <summary>上游/业务工单号</summary>
        public string OrderNo { get; set; } = string.Empty;
        /// <summary>来源系统：Manual / MES / ERP / Import / …</summary>
        public string? SourceSystem { get; set; }
        /// <summary>上游外部主键（与 SourceSystem 组合幂等）</summary>
        public string? ExternalId { get; set; }
        public string Status { get; set; } = "Released";
        public decimal PlannedQty { get; set; } = 1;
        public decimal CompletedQty { get; set; }
        /// <summary>待产产品类型（工艺匹配用，可选）</summary>
        public long? ProductTypeId { get; set; }
        /// <summary>产品侧属性 JSON（导入混用产品属性时落库，与工单属性分袋）</summary>
        public string? ProductAttributesJson { get; set; }
        public long? ProductionLineId { get; set; }
        public long? StationId { get; set; }
        /// <summary>是否进入开工队列（计划规则筛选后）</summary>
        public bool QueueEligible { get; set; } = true;
        /// <summary>被筛选出队列的原因</summary>
        public string? QueueFilterReason { get; set; }
        /// <summary>队列序号，越小越先开工</summary>
        public int? SortOrder { get; set; }
        /// <summary>最近应用的计划规则</summary>
        public long? PlanProfileId { get; set; }
        public DateTime? PlannedStart { get; set; }
        public DateTime? PlannedEnd { get; set; }
        public DateTime? ActualStartAt { get; set; }
        public DateTime? ActualEndAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrderType WorkOrderType { get; set; } = null!;
        public ProductionLine? ProductionLine { get; set; }
        public Station? Station { get; set; }
        public ICollection<WorkOrderAttributeValue> AttributeValues { get; set; } = new List<WorkOrderAttributeValue>();
        public ICollection<WorkOrderReport> Reports { get; set; } = new List<WorkOrderReport>();
    }
}
