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
        /// 采集周期（毫秒）
        /// </summary>
        public int PollingIntervalMs { get; set; } = 500;

        /// <summary>
        /// 是否启用数据采集
        /// </summary>
        public bool EnableCollection { get; set; } = true;

        // 后面可以继续扩展设备配置、信号列表等
    }
}
