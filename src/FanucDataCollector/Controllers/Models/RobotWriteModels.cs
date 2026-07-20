using System.ComponentModel.DataAnnotations;

namespace FanucDataCollector.Controllers.Models
{
    /// <summary>
    /// 单条写入项（REST）
    /// </summary>
    public class RobotWriteItemRequest
    {
        /// <summary>R / DI / DO / UO / GI / GO / PR_JOINT / PR_WORLD</summary>
        [Required]
        public string AddressType { get; set; } = string.Empty;

        [Range(1, 99999)]
        public int Address { get; set; }

        /// <summary>数值类（R / GI / GO）或数字型布尔（0/1）</summary>
        public double? Value { get; set; }

        /// <summary>布尔类（DI / DO / UO）；与 Value 二选一即可</summary>
        public bool? BoolValue { get; set; }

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
        public bool RequireConfiguredSignal { get; set; }
        public int MaxPendingPerDevice { get; set; }
        public int MaxCommandsPerBatch { get; set; }
        public int DefaultTimeoutMs { get; set; }
        public int CurrentPending { get; set; }
    }
}
