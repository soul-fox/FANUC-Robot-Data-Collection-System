namespace FanucDataCollector.Data.Entities
{
    public class WorkOrderType
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public long? ProductionLineId { get; set; }
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProductionLine? ProductionLine { get; set; }
        public ICollection<WorkOrderAttributeDefinition> AttributeDefinitions { get; set; } = new List<WorkOrderAttributeDefinition>();
        public ICollection<WorkOrder> WorkOrders { get; set; } = new List<WorkOrder>();
    }
}
