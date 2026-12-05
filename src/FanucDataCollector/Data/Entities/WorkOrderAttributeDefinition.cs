namespace FanucDataCollector.Data.Entities
{
    public class WorkOrderAttributeDefinition
    {
        public long Id { get; set; }
        public long WorkOrderTypeId { get; set; }
        public string AttributeKey { get; set; } = string.Empty;
        public string AttributeName { get; set; } = string.Empty;
        public string DataType { get; set; } = "string";
        public bool IsRequired { get; set; }
        public int DisplayOrder { get; set; }
        /// <summary>
        /// 条件公式规则 JSON：{ enabled, when:{key,op,value}, formula }；空=不计算
        /// </summary>
        public string? ComputeRuleJson { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrderType WorkOrderType { get; set; } = null!;
        public ICollection<WorkOrderAttributeValue> AttributeValues { get; set; } = new List<WorkOrderAttributeValue>();
    }
}
