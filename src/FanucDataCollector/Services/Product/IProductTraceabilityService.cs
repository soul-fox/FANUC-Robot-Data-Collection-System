using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Product
{
    /// <summary>
    /// 产品追溯服务接口
    /// </summary>
    public interface IProductTraceabilityService
    {
        /// <summary>
        /// 获取产品完整生命周期追溯报告
        /// </summary>
        Task<ProductTraceReport> GetFullTraceAsync(
            long productId,
            CancellationToken ct = default);

        /// <summary>
        /// 获取产品生产过程中的 InfluxDB 时序数据
        /// </summary>
        /// <param name="productId">产品ID</param>
        /// <param name="startTime">查询起始时间</param>
        /// <param name="endTime">查询结束时间</param>
        /// <param name="signalNames">信号名称过滤（null=全部）</param>
        /// <param name="aggregateWindow">
        /// 聚合窗口（留空=返回原始数据）
        /// 支持：10s / 30s / 1m / 5m / 10m / 30m / 1h
        /// 建议：查询超过10分钟时务必传此参数
        /// </param>
        /// <param name="maxPoints">最大返回数据点数（默认5000，最大20000）</param>
        /// <param name="ct">取消令牌</param>
        Task<TimeSeriesQueryResult> GetTimeSeriesDataAsync(
    long productId,
    DateTime? startTime = null,
    DateTime? endTime = null,
    List<string>? signalNames = null,
    string? aggregateWindow = null,
    int maxPoints = 5000,
    CancellationToken ct = default);
    }

    // ================================================================
    // 以下全部是干净的 DTO（不含任何 EF 导航属性）
    // ================================================================

    /// <summary>
    /// 产品追溯报告（顶层返回对象）
    /// </summary>
    public class ProductTraceReport
    {
        // ==================== 产品基本信息 ====================
        public long ProductId { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string ProductTypeName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>总加工时长（秒）</summary>
        public double? TotalDurationSeconds { get; set; }

        // ==================== 产品动态属性 ====================
        public Dictionary<string, string> Attributes { get; set; } = new();

        // ==================== 关联数据（全部使用 DTO，无导航属性） ====================
        public List<SessionSummaryDto> Sessions { get; set; } = new();
        public List<SnapshotSummaryDto> Snapshots { get; set; } = new();

        // ==================== 时间线（核心价值） ====================
        public List<TraceTimelineEvent> Timeline { get; set; } = new();

        // ==================== 统计摘要 ====================
        public TraceSummary Summary { get; set; } = new();
    }

    /// <summary>
    /// 主会话摘要 DTO（不含 EF 导航属性）
    /// </summary>
    public class SessionSummaryDto
    {
        public long Id { get; set; }
        public string SessionId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string? LineName { get; set; }
        public string StartTriggerSignal { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public string Status { get; set; } = string.Empty;
        public int RecoveryCount { get; set; }
        public double? DurationSeconds { get; set; }
    }

    /// <summary>
    /// 事件快照摘要 DTO（不含 EF 导航属性）
    /// </summary>
    public class SnapshotSummaryDto
    {
        public long Id { get; set; }
        public string SessionId { get; set; } = string.Empty;
        public string SnapshotType { get; set; } = string.Empty; // Instant / RecordingWindow
        public string EventType { get; set; } = string.Empty;
        public string? TriggerSignalName { get; set; }
        public DateTime StartTimestamp { get; set; }
        public DateTime? EndTimestamp { get; set; }
        public int? DurationSeconds { get; set; }
        public string? Description { get; set; }
        public bool HasSnapshotData { get; set; } // 是否已归档数据（不返回原始JSON节省带宽）

        //新增：归档的时间数据（json字符串，前端可直接解析）
        //仅RecordingWindow类型且已归档时才有值
        public string? SnapshotData { get; set; }
    }

    /// <summary>
    /// 时间线事件
    /// </summary>
    public class TraceTimelineEvent
    {
        public DateTime Timestamp { get; set; }
        public string EventType { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        /// <summary>来源：Product / Session / Snapshot</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>关联ID（SessionId 或 SnapshotId）</summary>
        public string? ReferenceId { get; set; }
    }

    /// <summary>
    /// 追溯统计摘要
    /// </summary>
    public class TraceSummary
    {
        public int SessionCount { get; set; }
        public int RecordingWindowCount { get; set; }
        public int InstantEventCount { get; set; }
        public int AlarmCount { get; set; }
    }

    /// <summary>
    /// InfluxDB 时序数据查询结果
    /// </summary>
    public class TimeSeriesQueryResult
    {
        public int PointCount { get; set; }
        public List<string> SessionIds { get; set; } = new();
        public List<string> SnapshotIds { get; set; } = new();

        /// <summary>是否已被聚合降采样</summary>
        public bool IsAggregated { get; set; }

        /// <summary>实际使用的聚合窗口（如 1m）</summary>
        public string? AggregateWindow { get; set; }

        /// <summary>是否触发了数据量截断</summary>
        public bool IsTruncated { get; set; }

        /// <summary>实际查询的时间范围（UTC）</summary>
        public string? QueryRangeUtc { get; set; }

        public List<TimeSeriesDataPointDto> DataPoints { get; set; } = new();
    }

    /// <summary>
    /// 时序数据点 DTO
    /// </summary>
    public class TimeSeriesDataPointDto
    {
        public DateTime Time { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public object? Value { get; set; }
        public bool IsAlarm { get; set; }
        public string? SessionId { get; set; }
        public string? SnapshotId { get; set; }
    }
}