using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Options
{
    public class DeviceConfigDto
    {
        public long Id { get; set; }

        public string DeviceType { get; set; } = string.Empty;   // FANUC / SIEMENS_S7 / MODBUS_TCP
        public string DeviceName { get; set; } = string.Empty;

        public bool Enable { get; set; } = true;
        public int PollingIntervalMs { get; set; } = 500;

        // 通用连接参数
        public string Ip { get; set; } = string.Empty;
        public int Port { get; set; } = 0;

        /// <summary>西门子 S7 机架号（仅 SIEMENS_S7 使用）</summary>
        public int? Rack { get; set; }
        /// <summary>西门子 S7 槽号（仅 SIEMENS_S7 使用）</summary>
        public int? Slot { get; set; }
    }
}
