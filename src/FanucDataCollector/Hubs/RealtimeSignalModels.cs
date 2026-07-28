namespace FanucDataCollector.Hubs
{
    /// <summary>
    /// 通用实时信号值（支持所有设备类型）
    /// </summary>
    public class RealtimeSignalValueDto
    {
        /// <summary>
        /// 信号名称（用户自定义，如：焊接电流、温度传感器1）
        /// </summary>
        public string SignalName { get; set; } = string.Empty;

        /// <summary>
        /// 地址类型（设备相关）
        /// - FANUC: R / PR_JOINT / PR_WORLD / DO / DI / GI / GO / UI / UO
        /// - Siemens S7: DB / M / I / Q
        /// - Modbus TCP: Coil / DiscreteInput / HoldingRegister / InputRegister
        /// - OPC UA: NodeId
        /// </summary>
        public string AddressType { get; set; } = string.Empty;

        /// <summary>
        /// 地址编号（整型地址，如 R[100] 的 100）
        /// 对于复杂地址（如 DB1.DBX0.0），可存储在 AddressRaw 中
        /// </summary>
        public int Address { get; set; }

        /// <summary>
        /// 原始地址字符串（可选，用于复杂地址）
        /// 例如：DB1.DBX0.0 / ns=2;s=Temperature
        /// </summary>
        public string? AddressRaw { get; set; }

        /// <summary>
        /// 当前值（可以是 bool / int / float / string / array）
        /// </summary>
        public object? Value { get; set; }

        /// <summary>
        /// 是否报警（超出安全范围）
        /// </summary>
        public bool IsAlarm { get; set; }

        /// <summary>
        /// 关联的主会话ID（可选）
        /// </summary>
        public string? SessionId { get; set; }

        /// <summary>
        /// 关联的录制窗口快照ID（可选）
        /// </summary>
        public string? SnapshotId { get; set; }

        /// <summary>
        /// 数据采集时间戳（设备本地时间，可选）
        /// 用于区分信号真实产生时间与推送时间
        /// </summary>
        public DateTime? SignalTimestamp { get; set; }
    }

    /// <summary>
    /// 一个设备、一个采集周期的实时数据批次
    /// </summary>
    public class RealtimeSignalBatchDto
    {
        /// <summary>
        /// 设备名称（唯一标识）
        /// </summary>
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 设备类型（用于前端动态适配显示）
        /// FANUC / SIEMENS_S7 / MODBUS_TCP / OPC_UA 等
        /// </summary>
        public string DeviceType { get; set; } = string.Empty;

        /// <summary>
        /// 本批次推送时间戳（UTC）
        /// </summary>
        public DateTime Timestamp { get; set; }

        /// <summary>
        /// 本批次信号列表
        /// </summary>
        public List<RealtimeSignalValueDto> Signals { get; set; } = new();
    }

    /// <summary>
    /// 设备连接状态变化事件
    /// </summary>
    public class DeviceConnectionStatusDto
    {
        public string DeviceName { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
        public bool IsConnected { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string? Reason { get; set; }  // 如："InitialConnection" / "Reconnected" / "NetworkError"
    }

    /// <summary>
    /// 报警事件（SignalR 推送用）
    /// </summary>
    public class AlarmEventDto
    {
        /// <summary>
        /// 报警 ID
        /// </summary>
        public long Id { get; set; }

        /// <summary>
        /// 设备名称
        /// </summary>
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 信号名称
        /// </summary>
        public string SignalName { get; set; } = string.Empty;

        /// <summary>
        /// 当前值
        /// </summary>
        public double CurrentValue { get; set; }

        /// <summary>
        /// 阈值
        /// </summary>
        public double Threshold { get; set; }

        /// <summary>
        /// 报警条件
        /// </summary>
        public string Condition { get; set; } = string.Empty;

        /// <summary>
        /// 是否动态阈值
        /// </summary>
        public bool IsDynamic { get; set; }

        /// <summary>
        /// 报警时间
        /// </summary>
        public DateTime AlarmTime { get; set; }

        /// <summary>
        /// 会话 ID
        /// </summary>
        public string SessionId { get; set; } = string.Empty;

        /// <summary>
        /// Recording Window ID
        /// </summary>
        public long RecordingWindowId { get; set; }

        /// <summary>
        /// 报警级别（Low / Medium / High / Critical）
        /// </summary>
        public string Severity { get; set; } = "Medium";

        /// <summary>
        /// 描述
        /// </summary>
        public string? Description { get; set; }
    }

    /// <summary>
    /// 规则联动 UI 事件（NotifyUi / RaiseAlarm 等）
    /// </summary>
    public class RuleEventDto
    {
        public string Topic { get; set; } = string.Empty;
        public long? RuleId { get; set; }
        public string? DeviceName { get; set; }
        public string? SignalName { get; set; }
        public object? Payload { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}