using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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

        /// <summary>
        /// 获取指定发那科设备的完整配置（包含信号地址表）
        /// </summary>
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
                DeviceType = device.DeviceType,
                DeviceName = device.DeviceName,
                Enable = device.Enable,
                PollingIntervalMs = device.PollingIntervalMs,
                Ip = device.Ip,
                Port = device.Port,
                Signals = signals
            };
        }

        /// <summary>
        /// 提前占位，暂时不支持西门子设备
        /// </summary>
        /// <param name="deviceName"></param>
        /// <returns></returns>
        public async Task<FanucConfig?> GetSiemensConfigAsync(string deviceName)
        {
            return null;
        }
    }
}
