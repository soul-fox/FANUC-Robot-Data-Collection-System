using System.ComponentModel.DataAnnotations;

namespace FanucDataCollector.Controllers.Models
{
    /// <summary>
    /// 单条写入项（REST）
    /// </summary>
    public class RobotWriteItemRequest
    {
        /// <summary>FANUC: R/DI/…；S7: DB/I/Q/M</summary>
        [Required]
        public string AddressType { get; set; } = string.Empty;

        /// <summary>FANUC 地址编号；S7 时可填 StartByte（兼容）</summary>
        [Range(0, 99999)]
        public int Address { get; set; }

        /// <summary>S7 DB 号（AddressType=DB）</summary>
        public int? DbNumber { get; set; }

        /// <summary>S7 起始字节</summary>
        public int? StartByte { get; set; }

        /// <summary>S7 Bool 位号 0-7</summary>
        public int? Bit { get; set; }

        /// <summary>S7: Bool / Byte / Int / UInt / DInt / UDInt / Real / LReal / String / WString</summary>
        public string? DataType { get; set; }

        /// <summary>S7 完整地址，如 DB1.DBX0.0（优先于拼装字段）</summary>
        [MaxLength(128)]
        public string? AddressRaw { get; set; }

        /// <summary>S7 String/WString 最大字符数（未配信号时必填；配了信号则用信号 Length）</summary>
        [Range(1, 16382)]
        public int? Length { get; set; }

        /// <summary>数值类（R / GI / GO / Int / DInt / Real）或数字型布尔（0/1）</summary>
        public double? Value { get; set; }

        /// <summary>布尔类（DI / DO / UO / Bool）；与 Value 二选一即可</summary>
        public bool? BoolValue { get; set; }

        /// <summary>S7 String / WString 文本；与 Value/BoolValue 互斥</summary>
        [MaxLength(4096)]
        public string? TextValue { get; set; }

        /// <summary>PR_JOINT / PR_WORLD：至少 6 个轴值</summary>
        public double[]? AxisValues { get; set; }

        /// <summary>PR_WORLD 姿态配置（最多 7 个 short，可选）</summary>
        public short[]? Config { get; set; }

        public short? UserFrame { get; set; }
        public short? UserTool { get; set; }

        /// <summary>客户端自定义标签，结果原样回传便于对账</summary>
        [MaxLength(128)]
        public string? ClientTag { get; set; }
    }

    /// <summary>
    /// 批量写入请求
    /// </summary>
    public class RobotWriteBatchRequest
    {
        [Required]
        [MinLength(1)]
        public List<RobotWriteItemRequest> Commands { get; set; } = new();

        /// <summary>允许写入未在信号表配置的地址（默认 false，走白名单）</summary>
        public bool AllowUnconfiguredAddresses { get; set; }

        /// <summary>整批超时毫秒；空则用配置默认值</summary>
        [Range(200, 60000)]
        public int? TimeoutMs { get; set; }

        /// <summary>操作人（审计）</summary>
        [MaxLength(64)]
        public string? Operator { get; set; }

        /// <summary>写入原因（审计）</summary>
        [MaxLength(256)]
        public string? Reason { get; set; }
    }

    /// <summary>
    /// 单写快捷请求（body 内一条命令）
    /// </summary>
    public class RobotWriteSingleRequest : RobotWriteItemRequest
    {
        public bool AllowUnconfiguredAddresses { get; set; }

        [Range(200, 60000)]
        public int? TimeoutMs { get; set; }

        [MaxLength(64)]
        public string? Operator { get; set; }

        [MaxLength(256)]
        public string? Reason { get; set; }
    }

    public class RobotWriteItemResultDto
    {
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }
        public string? AddressRaw { get; set; }
        public bool Success { get; set; }
        public string? Message { get; set; }
        public string? ClientTag { get; set; }
        public string? ErrorCode { get; set; }
    }

    public class RobotWriteBatchResultDto
    {
        public string DeviceName { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
        public bool Success { get; set; }
        public int Total { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public double ElapsedMs { get; set; }
        public List<RobotWriteItemResultDto> Results { get; set; } = new();
    }

    public class RobotWriteCapabilitiesDto
    {
        public string DeviceName { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
        public bool Connected { get; set; }
        public IReadOnlyList<string> SupportedAddressTypes { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> SupportedDataTypes { get; set; } = Array.Empty<string>();
        public bool RequireConfiguredSignal { get; set; }
        public int MaxPendingPerDevice { get; set; }
        public int MaxCommandsPerBatch { get; set; }
        public int DefaultTimeoutMs { get; set; }
        public int CurrentPending { get; set; }
    }
}
