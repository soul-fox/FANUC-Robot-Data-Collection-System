using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Options
{
    public class CollectorOptions
    {
        //配置类
        /// <summary>
        /// 是否启用数据采集
        /// </summary>
        public bool EnableCollection { get; set; } = true;

        /// <summary>
        /// 采集周期（毫秒）
        /// </summary>
        public int PollingIntervalMs { get; set; } = 500;

        /// <summary>
        /// FANUC 机器人 IP 地址（后期可扩展为多台）
        /// </summary>
        public string RobotIp { get; set; } = "127.0.0.1";

        /// <summary>
        /// FANUC 机器人端口（默认 0 表示使用 FRRJIF 默认端口）
        /// </summary>
        public int RobotPort { get; set; } = 0;

        // 后期可以继续扩展：
        // public List<SignalConfig> Signals { get; set; } = new();
        // public List<AlarmConfig> AlarmRules { get; set; } = new();
    }
}
