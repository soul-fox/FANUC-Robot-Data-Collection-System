namespace FanucDataCollector.Data.Entities
{
    /// <summary>工单报工审计（开工时可记一条 qty=0 的启动记录，或仅报工写入）</summary>
    public class WorkOrderReport
    {
        public long Id { get; set; }
        public long WorkOrderId { get; set; }
        public decimal ReportQty { get; set; }
        public decimal CompletedQtyAfter { get; set; }
        public bool IsComplete { get; set; }
        public string? Operator { get; set; }
        public string? Remark { get; set; }
        public long? RecipeDownloadTaskId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public WorkOrder WorkOrder { get; set; } = null!;
    }
}
