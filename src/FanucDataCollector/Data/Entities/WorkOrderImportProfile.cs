namespace FanucDataCollector.Data.Entities
{
    /// <summary>客户工单导入映射配置（字段名适配器）</summary>
    public class WorkOrderImportProfile
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>默认写入 SourceSystem</summary>
        public string SourceSystem { get; set; } = "Import";
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
        /// <summary>绑定的工单类型（一条方案一类）</summary>
        public long? WorkOrderTypeId { get; set; }
        /// <summary>属性来源含产品时绑定的产品类型</summary>
        public long? ProductTypeId { get; set; }
        /// <summary>WorkOrder | Product | Mixed</summary>
        public string AttributeSource { get; set; } = "WorkOrder";
        /// <summary>映射规则 JSON 数组</summary>
        public string MappingsJson { get; set; } = "[]";
        /// <summary>
        /// 整批收单全部成功后，将同范围（按本批工单的产线/工位）未开工 Released 工单作废为 Cancelled；
        /// 本批新进/更新的工单除外。
        /// </summary>
        public bool ClearUnstartedOnReceive { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
