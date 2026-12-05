using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.TimeSeries
{
    public class InfluxDBOptions
    {
        public string Url { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
        public string Organization { get; set; } = string.Empty;
        public string Bucket { get; set; } = string.Empty;

        /// <summary>
        /// Bucket 目标保留小时数。默认 720（30 天）；≤0 表示跳过检查。
        /// 仅当 <see cref="RetentionApply"/> 为 true 时才会真正 UpdateBucket。
        /// </summary>
        public int RetentionHours { get; set; } = 720;

        /// <summary>
        /// 是否在启动时把 bucket 保留期改成 RetentionHours。
        /// 默认 false：只记日志，避免升级时从「无限」静默压成 30 天删掉长历史。
        /// 实施确认现场不依赖更长追溯后再改为 true。
        /// </summary>
        public bool RetentionApply { get; set; } = false;

        public WriteOptionsConfig WriteOptions { get; set; } = new();
    }

    public class WriteOptionsConfig
    {
        public int BatchSize { get; set; } = 100;
        public int FlushIntervalMs { get; set; } = 1000;
        public int MaxRetries { get; set; } = 3;

        /// <summary>
        /// 异步写入队列容量（批次数）。默认 256。
        /// 一批常含数百～900 点，过深会把上百万点对象堆在内存；满了走 spool。
        /// </summary>
        public int QueueCapacity { get; set; } = 256;

        /// <summary>
        /// 内存队列中待写点数上限（与批次数双限）。默认 150000。
        /// 超过则本批直接落 spool，避免 Influx 变慢时堆长期高位。
        /// ≤0 表示不按点数限容。
        /// </summary>
        public int MaxPendingPoints { get; set; } = 150_000;

        /// <summary>Influx 写失败后最多再入队次数（不含首次）。超限改落 spool。</summary>
        public int MaxRequeueAttempts { get; set; } = 3;

        /// <summary>连续写失败达到该次数后打开熔断，入队侧降采样。</summary>
        public int CircuitBreakerFailureThreshold { get; set; } = 5;

        /// <summary>熔断打开时长（秒）。</summary>
        public int CircuitBreakerOpenSeconds { get; set; } = 30;

        /// <summary>熔断打开时保留每 N 个点中的 1 个（并始终保留最后一点）。</summary>
        public int DownsampleEveryN { get; set; } = 5;

        /// <summary>是否启用本地 spool（写失败/队列满时落盘，恢复后回灌）。</summary>
        public bool SpoolEnabled { get; set; } = true;

        /// <summary>spool 目录（相对 ContentRoot 或绝对路径）。</summary>
        public string SpoolDirectory { get; set; } = "App_Data/influx_spool";

        /// <summary>spool 文件数量上限；超出时删除最旧文件。</summary>
        public int SpoolMaxFiles { get; set; } = 5000;

        /// <summary>spool 总字节上限；超出时删除最旧文件。默认 512MB。</summary>
        public long SpoolMaxBytes { get; set; } = 512L * 1024 * 1024;
    }
}
