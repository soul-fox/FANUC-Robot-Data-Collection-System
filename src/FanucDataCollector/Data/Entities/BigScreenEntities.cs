namespace FanucDataCollector.Data.Entities
{
    public class ProductionStatDaily
    {
        public long Id { get; set; }
        public string StationCode { get; set; } = string.Empty;
        public string MetricKind { get; set; } = "output";
        /// <summary>产品类型/型号，空=未分类</summary>
        public string ProductType { get; set; } = string.Empty;
        public DateTime StatDate { get; set; }
        public decimal Qty { get; set; }
        public decimal? OkQty { get; set; }
        public decimal? CycleSec { get; set; }
        public decimal? WeldLenM { get; set; }
        public string? ExtraJson { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class BigScreenInspectionRecord
    {
        public long Id { get; set; }
        public string ChecklistId { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        /// <summary>点检项标题快照，便于导出可读</summary>
        public string? ItemTitle { get; set; }
        public string? OperatorName { get; set; }
        public bool Confirmed { get; set; } = true;
        /// <summary>confirm / cancel</summary>
        public string? ActionName { get; set; }
        public DateTime ConfirmedAt { get; set; } = DateTime.UtcNow;
        public string? Remark { get; set; }
        /// <summary>点检项示意图 URL 快照</summary>
        public string? ImageUrl { get; set; }
    }

    public class BigScreenActionLog
    {
        public long Id { get; set; }
        public string? ScreenId { get; set; }
        public string? OperatorName { get; set; }
        public string ActionName { get; set; } = string.Empty;
        public string? DetailText { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>大屏控件运行时状态（保养计数/计时等），与 layout 设计态分离</summary>
    public class BigScreenWidgetState
    {
        public long Id { get; set; }
        public string ScreenId { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string StateJson { get; set; } = "{}";
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>信号数值等控件按日最新值（一天一行，覆盖更新）</summary>
    public class BigScreenWidgetValueDaily
    {
        public long Id { get; set; }
        public string ScreenId { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string? Title { get; set; }
        public string? Unit { get; set; }
        public DateTime StatDate { get; set; }
        public double? NumericValue { get; set; }
        public string? TextValue { get; set; }
        public DateTime CapturedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>保养操作记录</summary>
    public class BigScreenMaintenanceRecord
    {
        public long Id { get; set; }
        public string ScreenId { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string EquipmentKey { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        /// <summary>done / reset / snooze</summary>
        public string ActionName { get; set; } = "done";
        public double? ValueAtAction { get; set; }
        public string? Mode { get; set; }
        public string? OperatorName { get; set; }
        public string? Remark { get; set; }
        public string? ImageUrl { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>大屏过程记录会话（开窗到关窗）</summary>
    public class BigScreenRecordSession
    {
        public long Id { get; set; }
        public string ScreenId { get; set; } = string.Empty;
        public string ScreenCode { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string Status { get; set; } = "open";
        public DateTime StartAt { get; set; } = DateTime.UtcNow;
        public DateTime? EndAt { get; set; }
        public int DurationMs { get; set; }
        public string CloseReason { get; set; } = string.Empty;
        public int SampleCount { get; set; }
        public string? AvgJson { get; set; }
        public string? LastJson { get; set; }
        public string SampleMode { get; set; } = "continuous";
        public int SampleDelayMs { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public class BigScreenRecordSample
    {
        public long Id { get; set; }
        public long SessionId { get; set; }
        public DateTime SampledAt { get; set; } = DateTime.UtcNow;
        public int ElapsedMs { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public double? NumericValue { get; set; }
        public string? RawValue { get; set; }
    }

    /// <summary>大屏产量开窗：一件产品从开到关一行</summary>
    public class BigScreenProductionCycle
    {
        public long Id { get; set; }
        public string ScreenId { get; set; } = string.Empty;
        public string ScreenCode { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string StationCode { get; set; } = string.Empty;
        public string Status { get; set; } = "open";
        public DateTime StartAt { get; set; } = DateTime.UtcNow;
        public DateTime? EndAt { get; set; }
        public int DurationMs { get; set; }
        public string CloseReason { get; set; } = string.Empty;
        public string ProductType { get; set; } = string.Empty;
        public decimal Qty { get; set; } = 1;
        public decimal? OkQty { get; set; }
        public decimal? CycleSec { get; set; }
        public string? LastJson { get; set; }
        public string? AvgJson { get; set; }
        public string? ComputedJson { get; set; }
        public int SampleCount { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>数据大屏布局（widgets JSON）</summary>
    public class BigScreen
    {
        public long Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int DesignWidth { get; set; } = 1920;
        public int DesignHeight { get; set; } = 1080;
        public string? Background { get; set; }
        public string ScaleMode { get; set; } = "stretch";
        public string LayoutJson { get; set; } = "{\"widgets\":[]}";
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
