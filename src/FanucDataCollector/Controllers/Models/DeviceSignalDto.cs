namespace FanucDataCollector.Controllers.Models
{
    /// <summary>跨设备类型的统一信号 DTO（API 出入参）</summary>
    public class DeviceSignalDto
    {
        public long Id { get; set; }
        public long DeviceConfigId { get; set; }
        public string DeviceType { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public string AddressType { get; set; } = string.Empty;
        /// <summary>FANUC 地址编号</summary>
        public int? Address { get; set; }
        /// <summary>S7 DB 号</summary>
        public int? DbNumber { get; set; }
        public int? StartByte { get; set; }
        public int? Bit { get; set; }
        public string? AddressRaw { get; set; }
        public string DataType { get; set; } = string.Empty;
        public int Length { get; set; } = 1;
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public bool EnableAlarm { get; set; } = true;
        public bool Enable { get; set; } = true;
    }
}
