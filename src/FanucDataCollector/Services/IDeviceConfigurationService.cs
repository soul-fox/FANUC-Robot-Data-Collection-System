using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;

namespace FanucDataCollector.Services
{
    public interface IDeviceConfigurationService
    {
        Task<List<DeviceConfigDto>> GetAllEnabledDevicesAsync();
        Task<FanucConfig?> GetFanucConfigAsync(string deviceName);
        Task<SiemensConfig?> GetSiemensConfigAsync(string deviceName);
    }
}
