using System.Globalization;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Siemens;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>按信号配置 ID 读当前值（文本），支持 FANUC / 西门子。</summary>
    public static class DeviceSignalTextReader
    {
        public static async Task<string> ReadAsync(
            IServiceProvider sp,
            string deviceName,
            long signalConfigId,
            CancellationToken ct = default)
        {
            var db = sp.GetRequiredService<DeviceCollectionDbContext>();
            var device = await db.DeviceConfigs.AsNoTracking()
                .FirstOrDefaultAsync(d => d.DeviceName == deviceName, ct)
                ?? throw new InvalidOperationException($"设备不存在: {deviceName}");

            var type = (device.DeviceType ?? "FANUC").Trim().ToUpperInvariant();
            if (type is "" or "FANUC")
            {
                var signal = await db.SignalFanucConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == signalConfigId && s.DeviceConfigId == device.Id, ct)
                    ?? throw new InvalidOperationException($"FANUC 信号配置不存在: #{signalConfigId}（设备 {deviceName}）");

                var fanuc = sp.GetRequiredService<FanucRobotManager>().Get(deviceName);
                if (fanuc == null || !fanuc.IsConnected)
                    throw new InvalidOperationException($"设备 {deviceName} 未连接");

                return (signal.AddressType ?? "").ToUpperInvariant() switch
                {
                    "R" => (await fanuc.ReadRAsync(signal.Address)).ToString(CultureInfo.InvariantCulture),
                    "GI" => (await fanuc.ReadGIAsync(signal.Address)).ToString(CultureInfo.InvariantCulture),
                    "GO" => (await fanuc.ReadGOAsync(signal.Address)).ToString(CultureInfo.InvariantCulture),
                    "DI" => (await fanuc.ReadDIAsync(signal.Address)) ? "1" : "0",
                    "DO" => (await fanuc.ReadDOAsync(signal.Address)) ? "1" : "0",
                    _ => throw new InvalidOperationException($"不支持地址类型 {signal.AddressType}")
                };
            }

            if (type is "SIEMENS_S7" or "SIEMENS" or "S7")
            {
                var signal = await db.SignalSiemensConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == signalConfigId && s.DeviceConfigId == device.Id, ct)
                    ?? throw new InvalidOperationException($"西门子信号配置不存在: #{signalConfigId}（设备 {deviceName}）");

                var siemens = sp.GetRequiredService<SiemensPlcManager>().Get(deviceName);
                if (siemens == null || !siemens.IsConnected)
                    throw new InvalidOperationException($"设备 {deviceName} 未连接");

                var value = await siemens.ReadSignalAsync(signal);
                if (value is bool b) return b ? "1" : "0";
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            throw new InvalidOperationException($"设备类型 {type} 暂不支持读取");
        }
    }
}
