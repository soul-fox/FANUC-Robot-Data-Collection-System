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
        public WriteOptionsConfig WriteOptions { get; set; } = new();
    }

    public class WriteOptionsConfig
    {
        public int BatchSize { get; set; } = 100;
        public int FlushIntervalMs { get; set; } = 1000;
        public int MaxRetries { get; set; } = 3;

        /// <summary>异步写入队列容量（批次数）。队列满时入队短超时失败，避免拖死采集环。</summary>
        public int QueueCapacity { get; set; } = 128;
    }
}
