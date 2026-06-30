using FanucDataCollector.Options;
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
        Task StartAsync(DeviceConfigDto config, CancellationToken stoppingToken);
    }
}
