using FanucDataCollector.Controllers.Models;

namespace FanucDataCollector.Services.Write
{
    /// <summary>
    /// 设备写入服务（当前完整实现 FANUC；其它 DeviceType 返回明确错误）
    /// </summary>
    public interface IRobotWriteService
    {
        Task<RobotWriteCapabilitiesDto> GetCapabilitiesAsync(string deviceName, CancellationToken ct = default);

        Task<RobotWriteBatchResultDto> WriteBatchAsync(
            string deviceName,
            RobotWriteBatchRequest request,
            CancellationToken ct = default);
    }
}
