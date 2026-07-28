namespace FanucDataCollector.Data.Entities
{
    /// <summary>产线（组织）</summary>
    public class ProductionLine
    {
        public long Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<Station> Stations { get; set; } = new List<Station>();
        public ICollection<WorkOrderType> WorkOrderTypes { get; set; } = new List<WorkOrderType>();
        public ICollection<WorkOrder> WorkOrders { get; set; } = new List<WorkOrder>();
    }
}
