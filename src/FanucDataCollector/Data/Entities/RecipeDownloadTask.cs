namespace FanucDataCollector.Data.Entities
{
    /// <summary>工艺下发任务（审计头）</summary>
    public class RecipeDownloadTask
    {
        public long Id { get; set; }
        public long? RecipeId { get; set; }
        public string TriggerSource { get; set; } = "manual";
        public long? WorkOrderId { get; set; }
        public long? ProductTypeId { get; set; }
        /// <summary>下发时的设备范围；空表示当时全量下发</summary>
        public string? DeviceScope { get; set; }
        public string Status { get; set; } = "Pending";
        /// <summary>AlarmOnly（默认）/ Interlock</summary>
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public string? Operator { get; set; }
        public string? Reason { get; set; }
        public string? Message { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? CompletedAt { get; set; }

        public ICollection<RecipeDownloadTaskItem> Items { get; set; } = new List<RecipeDownloadTaskItem>();
    }

    /// <summary>工艺下发任务明细</summary>
    public class RecipeDownloadTaskItem
    {
        public long Id { get; set; }
        public long TaskId { get; set; }
        public long SignalConfigId { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string? DeviceType { get; set; }
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }
        public string IntendedValue { get; set; } = string.Empty;
        public bool Success { get; set; }
        public string? Message { get; set; }
        public string? ErrorCode { get; set; }
        public string? ClientTag { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public RecipeDownloadTask Task { get; set; } = null!;
    }
}
