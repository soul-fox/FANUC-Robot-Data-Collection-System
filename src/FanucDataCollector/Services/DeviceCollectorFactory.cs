using FanucDataCollector.Services;
using FanucDataCollector.Services.Fanuc;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services
{
    public  class DeviceCollectorFactory
    {
        private readonly IServiceProvider _serviceProvider;

        public DeviceCollectorFactory(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        public IDeviceCollector Create(string deviceType)
        {
            return deviceType.ToUpper() switch
            {
                "FANUC" => _serviceProvider.GetRequiredService<FanucCollector>(),
                // 后续添加其他设备
                // "SIEMENS_S7" => _serviceProvider.GetRequiredService<SiemensCollector>(),
                _ => throw new NotSupportedException($"不支持的设备类型: {deviceType}")
            };
        }
    }
}
