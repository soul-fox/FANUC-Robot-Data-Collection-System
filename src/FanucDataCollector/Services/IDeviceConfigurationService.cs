using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services
{
    public interface IDeviceConfigurationService
    {
        /// <summary>
        /// 获取所有启用的设备配置
        /// </summary>
        Task<List<DeviceConfigDto>> GetAllEnabledDevicesAsync();

        /// <summary>
        /// 获取指定名称的发那科配置（包含信号地址表）
        /// </summary>
        Task<FanucConfig?> GetFanucConfigAsync(string deviceName);

        // 后面加西门子时可以继续扩展：
        // Task<SiemensConfig?> GetSiemensConfigAsync(string deviceName);
    }
}
