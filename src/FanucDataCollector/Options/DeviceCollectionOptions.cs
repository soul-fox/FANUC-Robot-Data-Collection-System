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
        public bool EnableCollection { get; set; } = true;
        public int DefaultPollingIntervalMs { get; set; } = 500;

        /// <summary>
        /// 设备配置列表（支持多设备）
        /// </summary>
        public List<DeviceConfigDto> Devices { get; set; } = new();
    }
}
