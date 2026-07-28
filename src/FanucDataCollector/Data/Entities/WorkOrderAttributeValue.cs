namespace FanucDataCollector.Data.Entities
{
    public class WorkOrderAttributeValue
    {
        public long Id { get; set; }
        public long WorkOrderId { get; set; }
        public long AttributeDefinitionId { get; set; }
        public string? AttributeValue { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrder WorkOrder { get; set; } = null!;
        public WorkOrderAttributeDefinition AttributeDefinition { get; set; } = null!;
    }
}
