using System;

namespace FanucDataCollector.Exceptions
{
    /// <summary>
    /// 异常严重程度
    /// </summary>
    public enum ExceptionSeverity
    {
        /// <summary>可忽略（记录日志即可）</summary>
        Trivial,

        /// <summary>低（单次失败，不影响整体）</summary>
        Low,

        /// <summary>中（影响单个设备，需要恢复）</summary>
        Medium,

        /// <summary>高（影响多个设备或核心功能）</summary>
        High,

        /// <summary>致命（服务无法继续运行）</summary>
        Critical
    }

    /// <summary>
    /// 异常恢复策略
    /// </summary>
    public enum RecoveryStrategy
    {
        /// <summary>忽略并继续</summary>
        Ignore,

        /// <summary>重试</summary>
        Retry,

        /// <summary>降级模式</summary>
        Degrade,

        /// <summary>失败转移</summary>
        Failover,

        /// <summary>停止服务</summary>
        Stop
    }

    // ==================== 基础异常类 ====================

    /// <summary>
    /// 数据采集异常基类
    /// </summary>
    public abstract class CollectorException : Exception
    {
        public string DeviceName { get; set; } = string.Empty;
        public ExceptionSeverity Severity { get; set; }
        public RecoveryStrategy SuggestedRecovery { get; set; }
        public bool IsRecoverable { get; set; } = true;
        public DateTime OccurredAt { get; set; } = DateTime.UtcNow;

        protected CollectorException(string message) : base(message) { }

        protected CollectorException(string message, Exception innerException)
            : base(message, innerException) { }
    }

    // ==================== 连接异常 ====================

    /// <summary>
    /// 连接异常基类
    /// </summary>
    public class ConnectionException : CollectorException
    {
        public string RemoteHost { get; set; } = string.Empty;
        public int Port { get; set; }
        public int RetryCount { get; set; }

        public ConnectionException(string message) : base(message)
        {
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }

        public ConnectionException(string message, Exception innerException)
            : base(message, innerException)
        {
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }
    }

    /// <summary>
    /// 初始连接失败
    /// </summary>
    public class InitialConnectionFailedException : ConnectionException
    {
        public InitialConnectionFailedException(string deviceName, string host, int port)
            : base($"设备 {deviceName} 初始连接失败: {host}:{port}")
        {
            DeviceName = deviceName;
            RemoteHost = host;
            Port = port;
            Severity = ExceptionSeverity.High;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }
    }

    /// <summary>
    /// 连接中断
    /// </summary>
    public class ConnectionLostException : ConnectionException
    {
        public TimeSpan UptimeBeforeLoss { get; set; }

        public ConnectionLostException(string deviceName, TimeSpan uptime)
            : base($"设备 {deviceName} 连接中断（运行了 {uptime.TotalMinutes:F1} 分钟）")
        {
            DeviceName = deviceName;
            UptimeBeforeLoss = uptime;
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }
    }

    /// <summary>
    /// 连接超时
    /// </summary>
    public class ConnectionTimeoutException : ConnectionException
    {
        public int TimeoutMs { get; set; }

        public ConnectionTimeoutException(string deviceName, int timeoutMs)
            : base($"设备 {deviceName} 连接超时（{timeoutMs}ms）")
        {
            DeviceName = deviceName;
            TimeoutMs = timeoutMs;
            Severity = ExceptionSeverity.Low;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }
    }

    // ==================== 读取异常 ====================

    /// <summary>
    /// 读取异常基类
    /// </summary>
    public class ReadException : CollectorException
    {
        public string SignalName { get; set; } = string.Empty;
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }

        public ReadException(string message) : base(message)
        {
            Severity = ExceptionSeverity.Low;
            SuggestedRecovery = RecoveryStrategy.Ignore;
        }

        public ReadException(string message, Exception innerException)
            : base(message, innerException)
        {
            Severity = ExceptionSeverity.Low;
            SuggestedRecovery = RecoveryStrategy.Ignore;
        }
    }

    /// <summary>
    /// 信号读取失败
    /// </summary>
    public class SignalReadFailedException : ReadException
    {
        public int ConsecutiveFailures { get; set; }

        public SignalReadFailedException(string deviceName, string signalName, string addressType, int address, int consecutiveFailures = 1)
            : base($"设备 {deviceName} 信号 {signalName} ({addressType}[{address}]) 读取失败")
        {
            DeviceName = deviceName;
            SignalName = signalName;
            AddressType = addressType;
            Address = address;
            ConsecutiveFailures = consecutiveFailures;

            // 连续失败超过 5 次，提升严重等级
            if (consecutiveFailures > 5)
            {
                Severity = ExceptionSeverity.Medium;
                SuggestedRecovery = RecoveryStrategy.Degrade;
            }
        }
    }

    /// <summary>
    /// 数据校验失败
    /// </summary>
    public class DataValidationException : ReadException
    {
        public object? InvalidValue { get; set; }
        public string ValidationRule { get; set; } = string.Empty;

        public DataValidationException(string deviceName, string signalName, object? value, string rule)
            : base($"设备 {deviceName} 信号 {signalName} 数据校验失败: {value} (规则: {rule})")
        {
            DeviceName = deviceName;
            SignalName = signalName;
            InvalidValue = value;
            ValidationRule = rule;
            Severity = ExceptionSeverity.Trivial;
            SuggestedRecovery = RecoveryStrategy.Ignore;
        }
    }

    // ==================== 写入异常 ====================

    /// <summary>
    /// 写入异常基类
    /// </summary>
    public class WriteException : CollectorException
    {
        public int PointsLost { get; set; }
        public string TargetDatabase { get; set; } = "InfluxDB";

        public WriteException(string message) : base(message)
        {
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }

        public WriteException(string message, Exception innerException)
            : base(message, innerException)
        {
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }
    }

    /// <summary>
    /// InfluxDB 不可达
    /// </summary>
    public class InfluxDbUnreachableException : WriteException
    {
        public string InfluxDbUrl { get; set; } = string.Empty;
        public int ConsecutiveFailures { get; set; }

        public InfluxDbUnreachableException(string url, int pointsLost, int consecutiveFailures)
            : base($"InfluxDB 不可达: {url}，丢失 {pointsLost} 条数据")
        {
            InfluxDbUrl = url;
            PointsLost = pointsLost;
            ConsecutiveFailures = consecutiveFailures;

            // 连续失败超过 10 次，提升严重等级
            if (consecutiveFailures > 10)
            {
                Severity = ExceptionSeverity.High;
                SuggestedRecovery = RecoveryStrategy.Degrade;
            }
        }
    }

    /// <summary>
    /// 批次过大导致写入失败
    /// </summary>
    public class BatchTooLargeException : WriteException
    {
        public int BatchSize { get; set; }
        public int RecommendedSize { get; set; }

        public BatchTooLargeException(int batchSize, int recommendedSize)
            : base($"写入批次过大: {batchSize}，建议减小到 {recommendedSize}")
        {
            BatchSize = batchSize;
            RecommendedSize = recommendedSize;
            Severity = ExceptionSeverity.Low;
            SuggestedRecovery = RecoveryStrategy.Degrade;
        }
    }

    // ==================== 数据库异常 ====================

    /// <summary>
    /// 数据库异常基类
    /// </summary>
    public class DatabaseException : CollectorException
    {
        public string Operation { get; set; } = string.Empty;

        public DatabaseException(string message) : base(message)
        {
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }

        public DatabaseException(string message, Exception innerException)
            : base(message, innerException)
        {
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Retry;
        }
    }

    /// <summary>
    /// 数据库连接池耗尽
    /// </summary>
    public class DatabasePoolExhaustedException : DatabaseException
    {
        public int ActiveConnections { get; set; }
        public int MaxConnections { get; set; }

        public DatabasePoolExhaustedException(int active, int max)
            : base($"数据库连接池耗尽: {active}/{max}")
        {
            ActiveConnections = active;
            MaxConnections = max;
            Severity = ExceptionSeverity.High;
            SuggestedRecovery = RecoveryStrategy.Degrade;
        }
    }

    // ==================== 业务异常 ====================

    /// <summary>
    /// 业务异常基类
    /// </summary>
    public class BusinessException : CollectorException
    {
        public BusinessException(string message) : base(message)
        {
            Severity = ExceptionSeverity.Low;
            SuggestedRecovery = RecoveryStrategy.Ignore;
        }

        public BusinessException(string message, Exception innerException)
            : base(message, innerException)
        {
            Severity = ExceptionSeverity.Low;
            SuggestedRecovery = RecoveryStrategy.Ignore;
        }
    }

    /// <summary>
    /// 配置错误
    /// </summary>
    public class ConfigurationException : BusinessException
    {
        public string ConfigKey { get; set; } = string.Empty;
        public string? InvalidValue { get; set; }

        public ConfigurationException(string deviceName, string key, string? value)
            : base($"设备 {deviceName} 配置错误: {key} = {value}")
        {
            DeviceName = deviceName;
            ConfigKey = key;
            InvalidValue = value;
            Severity = ExceptionSeverity.Medium;
            SuggestedRecovery = RecoveryStrategy.Stop;
            IsRecoverable = false;
        }
    }
}