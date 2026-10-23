using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Siemens;

namespace FanucDataCollector.Services
{
    public class DeviceCollectorFactory
    {
        private readonly IServiceProvider _serviceProvider;

        public DeviceCollectorFactory(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        public IDeviceCollector Create(string deviceType)
        {
            return (deviceType ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                "FANUC" or "" => _serviceProvider.GetRequiredService<FanucCollector>(),
                "SIEMENS_S7" => _serviceProvider.GetRequiredService<SiemensCollector>(),
                _ => throw new NotSupportedException($"不支持的设备类型: {deviceType}")
            };
        }
    }
}
