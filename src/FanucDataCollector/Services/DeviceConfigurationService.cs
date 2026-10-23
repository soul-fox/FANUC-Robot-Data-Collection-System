using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services
{
    public class DeviceConfigurationService : IDeviceConfigurationService
    {
        private readonly DeviceCollectionDbContext _dbContext;

        public DeviceConfigurationService(DeviceCollectionDbContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task<List<DeviceConfigDto>> GetAllEnabledDevicesAsync()
        {
            return await _dbContext.DeviceConfigs
                .Where(x => x.Enable)
                .ToListAsync();
        }

        public async Task<FanucConfig?> GetFanucConfigAsync(string deviceName)
        {
            var device = await _dbContext.DeviceConfigs
                .FirstOrDefaultAsync(x => x.DeviceType == "FANUC" &&
                                          x.DeviceName == deviceName &&
                                          x.Enable);

            if (device == null) return null;

            var signals = await _dbContext.SignalFanucConfigs
                .Where(x => x.DeviceConfigId == device.Id)
                .ToListAsync();

            return new FanucConfig
            {
                Id = device.Id,
                DeviceType = device.DeviceType,
                DeviceName = device.DeviceName,
                Enable = device.Enable,
                PollingIntervalMs = device.PollingIntervalMs,
                Ip = device.Ip,
                Port = device.Port,
                Rack = device.Rack,
                Slot = device.Slot,
                Signals = signals
            };
        }

        public async Task<SiemensConfig?> GetSiemensConfigAsync(string deviceName)
        {
            var device = await _dbContext.DeviceConfigs
                .FirstOrDefaultAsync(x => x.DeviceType == "SIEMENS_S7" &&
                                          x.DeviceName == deviceName &&
                                          x.Enable);
            if (device == null) return null;

            var signals = await _dbContext.SignalSiemensConfigs
                .Where(x => x.DeviceConfigId == device.Id && x.Enable)
                .ToListAsync();

            return new SiemensConfig
            {
                Id = device.Id,
                DeviceType = device.DeviceType,
                DeviceName = device.DeviceName,
                Enable = device.Enable,
                PollingIntervalMs = device.PollingIntervalMs,
                Ip = device.Ip,
                Port = device.Port > 0 ? device.Port : 102,
                Rack = device.Rack ?? 0,
                Slot = device.Slot ?? 1,
                Signals = signals
            };
        }
    }
}
