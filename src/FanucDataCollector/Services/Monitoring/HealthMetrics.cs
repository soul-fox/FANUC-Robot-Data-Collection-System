using System;
using System.Threading;

namespace FanucDataCollector.Services.Monitoring
{
    /// <summary>
    /// 单个设备的运行时指标
    /// </summary>
    public class DeviceHealthMetrics
    {
        public string DeviceName { get; set; } = string.Empty;

        // ==================== 连接状态 ====================
        public bool IsConnected { get; set; }
        public DateTime? LastConnectedTime { get; set; }
        public DateTime? LastDisconnectedTime { get; set; }

        // ⚠️ 改为字段（field），支持 Interlocked 原子操作
        private long _totalReconnectAttempts;
        private long _successfulReconnects;

        public long TotalReconnectAttempts => _totalReconnectAttempts;
        public long SuccessfulReconnects => _successfulReconnects;

        // ==================== 数据采集 ====================
        private long _totalCollectionCycles;
        private long _totalPointsCollected;
        private long _totalPointsWritten;
        private long _totalWriteFailures;
        private long _totalPointsWriteFailed;

        public long TotalCollectionCycles => _totalCollectionCycles;
        public long TotalPointsCollected => _totalPointsCollected;
        public long TotalPointsWritten => _totalPointsWritten;
        /// <summary>写入失败批次数（事件次数）。</summary>
        public long TotalWriteFailures => _totalWriteFailures;
        /// <summary>写入失败丢失的点数。</summary>
        public long TotalPointsWriteFailed => _totalPointsWriteFailed;

        // ==================== 异常统计 ====================
        private long _totalExceptions;

        public long TotalExceptions => _totalExceptions;
        public DateTime? LastExceptionTime { get; set; }
        public string? LastExceptionMessage { get; set; }

        // ==================== 性能指标 ====================
        public double AverageCollectionTimeMs { get; set; }
        public double AverageWriteTimeMs { get; set; }

        // ==================== 会话统计 ====================
        public int ActiveSessionsCount { get; set; }
        public int ActiveRecordingWindowsCount { get; set; }

        /// <summary>
        /// 写入成功率 = 成功点数 / (成功点数 + 失败点数)。
        /// 尚无任何写入尝试时返回 null（避免 0/0 显示成 100%）。
        /// </summary>
        public double? WriteSuccessRate
        {
            get
            {
                var attempted = _totalPointsWritten + _totalPointsWriteFailed;
                if (attempted <= 0) return null;
                return (double)_totalPointsWritten / attempted * 100;
            }
        }

        // ==================== 内部方法：原子操作 ====================

        internal void IncrementReconnectAttempts()
        {
            Interlocked.Increment(ref _totalReconnectAttempts);
        }

        internal void IncrementSuccessfulReconnects()
        {
            Interlocked.Increment(ref _successfulReconnects);
        }

        internal void IncrementCollectionCycles()
        {
            Interlocked.Increment(ref _totalCollectionCycles);
        }

        internal void AddPointsCollected(long count)
        {
            Interlocked.Add(ref _totalPointsCollected, count);
        }

        internal void AddPointsWritten(long count)
        {
            Interlocked.Add(ref _totalPointsWritten, count);
        }

        internal void IncrementWriteFailures()
        {
            Interlocked.Increment(ref _totalWriteFailures);
        }

        internal void AddPointsWriteFailed(long count)
        {
            Interlocked.Add(ref _totalPointsWriteFailed, count);
        }

        internal void IncrementExceptions()
        {
            Interlocked.Increment(ref _totalExceptions);
        }
    }

    /// <summary>
    /// 全局系统指标（内部状态，Uptime 为 TimeSpan）
    /// </summary>
    public class SystemHealthMetrics
    {
        // ==================== 进程资源 ====================
        public long WorkingSetMemoryMB { get; set; }
        public long PrivateMemoryMB { get; set; }
        public double CpuUsagePercent { get; set; }
        public int ThreadCount { get; set; }
        public int HandleCount { get; set; }

        // ==================== 运行时间 ====================
        public TimeSpan Uptime { get; set; }
        public DateTime StartTime { get; set; }

        // ==================== GC 信息 ====================
        public long Gen0Collections { get; set; }
        public long Gen1Collections { get; set; }
        public long Gen2Collections { get; set; }
        public long TotalMemoryMB { get; set; }
    }

    /// <summary>
    /// 系统健康指标对外快照（API 返回；Uptime 为秒数，对齐前端）
    /// </summary>
    public class SystemHealthSnapshot
    {
        public long WorkingSetMemoryMB { get; set; }
        public long PrivateMemoryMB { get; set; }
        public double CpuUsagePercent { get; set; }
        public int ThreadCount { get; set; }
        public int HandleCount { get; set; }
        public double Uptime { get; set; }
        public DateTime StartTime { get; set; }
        public long Gen0Collections { get; set; }
        public long Gen1Collections { get; set; }
        public long Gen2Collections { get; set; }
        public long TotalMemoryMB { get; set; }
    }
}