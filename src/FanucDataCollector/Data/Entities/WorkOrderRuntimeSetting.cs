namespace FanucDataCollector.Data.Entities
{
    /// <summary>
    /// 工单运行时全局设置（单行表，Id 固定为 1）。
    /// </summary>
    public class WorkOrderRuntimeSetting
    {
        public long Id { get; set; } = 1;

        /// <summary>
        /// Multi=允许多条同时 Active；
        /// SinglePerLineDevice=同一产线同一设备仅允许一条 Active。
        /// </summary>
        public string StartConcurrencyMode { get; set; } = "SinglePerLineDevice";

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
