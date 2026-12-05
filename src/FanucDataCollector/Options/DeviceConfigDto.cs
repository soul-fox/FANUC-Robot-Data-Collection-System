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

        /// <summary>是否启用心跳写入（设备级后台定时写信号）</summary>
        public bool HeartbeatEnable { get; set; }
        /// <summary>心跳周期毫秒（建议 >=200）</summary>
        public int HeartbeatIntervalMs { get; set; } = 1000;
        /// <summary>心跳写入信号配置 ID（随 DeviceType 路由 FANUC/S7 分表）</summary>
        public long? HeartbeatSignalConfigId { get; set; }
        /// <summary>心跳模式：fixed=固定值 / toggle=两值交替（默认 toggle）</summary>
        public string HeartbeatMode { get; set; } = "toggle";
        /// <summary>心跳值 A（固定模式唯一值；交替模式第一值）</summary>
        public string? HeartbeatValue { get; set; } = "1";
        /// <summary>心跳值 B（仅交替模式，与 A 轮流写入）</summary>
        public string? HeartbeatValueAlt { get; set; } = "0";
    }
}
