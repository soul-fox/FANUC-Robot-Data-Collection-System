namespace FanucDataCollector.Data.Entities
{
    /// <summary>工位（可关联设备）</summary>
    public class Station
    {
        public long Id { get; set; }
        public long ProductionLineId { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>关联 device_configs.id，可选</summary>
        public long? DeviceConfigId { get; set; }
        public string? Description { get; set; }
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProductionLine ProductionLine { get; set; } = null!;
        public ICollection<WorkOrder> WorkOrders { get; set; } = new List<WorkOrder>();
    }
}
