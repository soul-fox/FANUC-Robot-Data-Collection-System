namespace FanucDataCollector.Data.Entities
{
    /// <summary>子前端控件运行时状态（计时/计数等），与 layout 设计态分离</summary>
    public class SubFrontendWidgetState
    {
        public long Id { get; set; }
        public string ConsoleCode { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string StateJson { get; set; } = "{}";
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
