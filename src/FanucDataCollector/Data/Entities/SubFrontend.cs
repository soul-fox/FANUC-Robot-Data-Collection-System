namespace FanucDataCollector.Data.Entities
{
    /// <summary>客户定制子前端（线边操作台布局）</summary>
    public class SubFrontend
    {
        public long Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        /// <summary>sidebar | bottom</summary>
        public string NavMode { get; set; } = "sidebar";
        public string? Description { get; set; }
        /// <summary>pages/widgets JSON</summary>
        public string LayoutJson { get; set; } = "{\"pages\":[]}";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
