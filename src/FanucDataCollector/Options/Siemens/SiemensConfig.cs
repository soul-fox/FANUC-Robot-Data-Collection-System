using FanucDataCollector.Options;

namespace FanucDataCollector.Options.Siemens
{
    /// <summary>西门子设备运行时配置（主配置 + 信号列表）</summary>
    public class SiemensConfig : DeviceConfigDto
    {
        public List<SiemensSignalConfig> Signals { get; set; } = new();
    }
}
