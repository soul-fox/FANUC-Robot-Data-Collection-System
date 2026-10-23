namespace FanucDataCollector.Data.Entities
{
    /// <summary>工单入口：定义进单通道并绑定设备范围与产品匹配方案。</summary>
    public class WorkIntakeProfile
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>PushApi / PullApi / FileImport / DeviceSignal</summary>
        public string ChannelType { get; set; } = "DeviceSignal";
        public long? ProductionLineId { get; set; }
        /// <summary>设备范围；与 StationId 至少填其一</summary>
        public string? DeviceName { get; set; }
        public long? StationId { get; set; }
        public bool Enable { get; set; } = true;
        public long? ImportMappingId { get; set; }
        public long? SignalConfigId { get; set; }
        public long? ProductMatchProfileId { get; set; }
        /// <summary>
        /// 工艺匹配方案：绑定 Template 配方 ID（取值方案组）。
        /// 匹配时只在该模板下的 Specific 取值方案中选择；未配置则全产品类型匹配。
        /// </summary>
        public long? RecipeMatchProfileId { get; set; }
        public string? PullConfigJson { get; set; }
        public bool DownloadOnMatch { get; set; } = true;
        /// <summary>Product（默认）| WorkOrder（禁止建产品，用工单追溯）</summary>
        public string TraceMode { get; set; } = "Product";
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
