namespace FanucDataCollector.Options
{
    /// <summary>
    /// 机器人写入限流与安全策略（避免拖垮采集、避免静默丢包）
    /// </summary>
    public class RobotWriteOptions
    {
        public const string SectionName = "RobotWrite";

        /// <summary>单设备同时排队中的最大写请求数；满则明确失败 WRITE_QUEUE_FULL，不丢包。</summary>
        public int MaxPendingPerDevice { get; set; } = 8;

        /// <summary>
        /// 单次调用内部拆批时每片最多条数；超过则自动拆成多批顺序写入（工艺表大包场景）。
        /// API 单次提交仍受此值约束的「每片」大小，总条数不再硬拒。
        /// </summary>
        public int MaxCommandsPerBatch { get; set; } = 50;

        /// <summary>单次写入（整批）默认超时毫秒。</summary>
        public int DefaultTimeoutMs { get; set; } = 5000;

        /// <summary>单次写入（整批）最大允许超时毫秒。</summary>
        public int MaxTimeoutMs { get; set; } = 15000;

        /// <summary>
        /// 默认仅允许写入「信号配置表中已配置」的地址。
        /// 请求可显式 AllowUnconfiguredAddresses=true 绕过（工程调试）。
        /// </summary>
        public bool RequireConfiguredSignal { get; set; } = true;

        /// <summary>是否校验信号配置中的 MinValue/MaxValue（有配置时）。</summary>
        public bool EnforceSignalValueRange { get; set; } = true;
    }
}
