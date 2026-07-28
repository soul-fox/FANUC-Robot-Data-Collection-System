namespace FanucDataCollector.Data.Entities
{
    /// <summary>上游工单收单审计</summary>
    public class WorkOrderReceiveLog
    {
        public long Id { get; set; }
        public string? BatchId { get; set; }
        public string SourceSystem { get; set; } = "Upstream";
        public string? ExternalId { get; set; }
        public string OrderNo { get; set; } = string.Empty;
        public long? WorkOrderId { get; set; }
        /// <summary>Created / Updated / Skipped / Failed</summary>
        public string Action { get; set; } = string.Empty;
        public bool AutoDownloadRecipe { get; set; }
        public bool AutoStart { get; set; }
        public long? RecipeTaskId { get; set; }
        public bool Success { get; set; } = true;
        public string? Message { get; set; }
        public string? RequestJson { get; set; }
        public string? Operator { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
