namespace FanucDataCollector.Options
{
    /// <summary>上游对接选项（阶段 6 轻鉴权）。ApiKey 为空则不校验（开发友好）。</summary>
    public class UpstreamOptions
    {
        public const string SectionName = "Upstream";

        /// <summary>MES/ERP 调用收单 API 时需携带的密钥；空=不启用校验</summary>
        public string? ApiKey { get; set; }
    }
}
