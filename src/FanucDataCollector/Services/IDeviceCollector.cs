using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services
{
    //设备采集接口
    public interface IDeviceCollector
    {
        /// <summary>
        /// 设备类型（如：FANUC、PLC_SIEMENS、PLC_MITSUBISHI 等）
        /// </summary>
        string DeviceType { get; }

        /// <summary>
        /// 启动采集
        /// </summary>
        Task StartAsync(CancellationToken stoppingToken);

        /// <summary>
        /// 停止采集
        /// </summary>
        Task StopAsync();
    }
}
