using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace FanucDataCollector.Options
{
    public class DeviceCollectionOptions
    {
        /// <summary>
        /// 是否全局启用采集
        /// </summary>
        public bool EnableCollection { get; set; } = true;

        /// <summary>
        /// 默认采集周期（毫秒）
        /// </summary>
        public int DefaultPollingIntervalMs { get; set; } = 500;

        /// <summary>
        /// 设备配置列表（支持多种设备）
        /// </summary>
        public List<DeviceConfig> Devices { get; set; } = new();
    }

    // 设备配置基类
    [JsonConverter(typeof(DeviceConfigJsonConverter))]

    public abstract class DeviceConfig
    {
        public string DeviceType { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int PollingIntervalMs { get; set; } = 500;
    }

    public class FanucConfig : DeviceConfig
    {
        public string Ip { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 0;

        // 后期可扩展信号规则
        // public List<FanucSignalConfig> Signals { get; set; } = new();
    }
}
