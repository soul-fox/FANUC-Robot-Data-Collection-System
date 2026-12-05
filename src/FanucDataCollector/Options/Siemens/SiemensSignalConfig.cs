namespace FanucDataCollector.Options.Siemens
{
    /// <summary>西门子 S7 信号地址配置（独立表，勿与 FanucSignalConfig 混用）</summary>
    public class SiemensSignalConfig
    {
        public long Id { get; set; }
        public long DeviceConfigId { get; set; }
        public string SignalName { get; set; } = string.Empty;
        /// <summary>DB / I / Q / M</summary>
        public string AddressType { get; set; } = "DB";
        /// <summary>仅 AddressType=DB 时有效</summary>
        public int? DbNumber { get; set; }
        public int StartByte { get; set; }
        /// <summary>Bool 位号 0-7</summary>
        public int? Bit { get; set; }
        /// <summary>Bool / Byte / Int / UInt / DInt / UDInt / Real / LReal / String / WString</summary>
        public string DataType { get; set; } = "Bool";
        /// <summary>展示用，如 DB1.DBX0.0；String/WString 为 DB1.DBB0 (String[n])</summary>
        public string? AddressRaw { get; set; }
        /// <summary>一般类型占位；String/WString 为 PLC 声明的最大字符数</summary>
        public int Length { get; set; } = 1;
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public bool EnableAlarm { get; set; } = true;
        public bool Enable { get; set; } = true;
    }
}
