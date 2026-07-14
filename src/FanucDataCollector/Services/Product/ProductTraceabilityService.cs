using FanucDataCollector.Data;
using FanucDataCollector.Services.TimeSeries;
using InfluxDB.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Product
{
    public class ProductTraceabilityService : IProductTraceabilityService
    {
        private readonly DeviceCollectionDbContext _dbContext;
        private readonly IProductManagementService _productService;
        private readonly InfluxDBClient? _influxClient;
        private readonly InfluxDBOptions? _influxOptions;
        private readonly ILogger<ProductTraceabilityService> _logger;

        public ProductTraceabilityService(
            DeviceCollectionDbContext dbContext,
            IProductManagementService productService,
            ILogger<ProductTraceabilityService> logger,
            InfluxDBClient? influxClient = null,
            InfluxDBOptions? influxOptions = null)
        {
            _dbContext = dbContext;
            _productService = productService;
            _logger = logger;
            _influxClient = influxClient;
            _influxOptions = influxOptions;
        }

        // ================================================================
        // GetFullTraceAsync
        // ================================================================

        public async Task<ProductTraceReport> GetFullTraceAsync(
            long productId,
            CancellationToken ct = default)
        {
            // 1. 查询产品基础信息（不 Include 导航属性，防止循环引用）
            var product = await _dbContext.Products
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == productId, ct);

            if (product == null)
                throw new ArgumentException($"产品不存在: {productId}");

            // 2. 单独查询产品类型名称
            var productTypeName = await _dbContext.ProductTypes
                .AsNoTracking()
                .Where(t => t.Id == product.ProductTypeId)
                .Select(t => t.Name)
                .FirstOrDefaultAsync(ct) ?? "";

            // 3. 查询动态属性
            var attributes = await _productService.GetAttributesAsync(productId, ct);

            // 4. 查询关联主会话（只取需要的字段，不加载导航属性）
            var sessionEntities = await _dbContext.ProductionCycleSessions
                .AsNoTracking()
                .Where(s => s.ProductId == productId)
                .OrderBy(s => s.StartTime)
                .ToListAsync(ct);

            // 5. 查询关联快照（只取需要的字段，不加载导航属性）
            var snapshotEntities = await _dbContext.EventSnapshots
                .AsNoTracking()
                .Where(s => s.ProductId == productId)
                .OrderBy(s => s.StartTimestamp)
                .ToListAsync(ct);

            // 6. 映射到干净的 DTO
            var sessions = sessionEntities.Select(s => new SessionSummaryDto
            {
                Id = s.Id,
                SessionId = s.SessionId,
                DeviceName = s.DeviceName,
                LineName = s.LineName,
                StartTriggerSignal = s.StartTriggerSignal ?? "",
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                Status = s.Status,
                RecoveryCount = s.RecoveryCount,
                DurationSeconds = s.EndTime.HasValue
                    ? (s.EndTime.Value - s.StartTime).TotalSeconds
                    : null
            }).ToList();

            var snapshots = snapshotEntities.Select(s => new SnapshotSummaryDto
            {
                Id = s.Id,
                SessionId = s.SessionId,
                SnapshotType = s.SnapshotType,
                EventType = s.EventType,
                TriggerSignalName = s.TriggerSignalName,
                StartTimestamp = s.StartTimestamp,
                EndTimestamp = s.EndTimestamp,
                DurationSeconds = s.DurationSeconds,
                Description = s.Description,
                HasSnapshotData = !string.IsNullOrEmpty(s.SnapshotData),

                //新增：仅RecorddingWindow 类型才传递完整JSON （节省带宽）
                SnapshotData = s.SnapshotType == "RecordingWindow"? s.SnapshotData : null
            }).ToList();

            // 7. 构建时间线
            var timeline = BuildTimeline(product, sessions, snapshots);

            // 8. 构建统计摘要
            var summary = new TraceSummary
            {
                SessionCount = sessions.Count,
                RecordingWindowCount = snapshots.Count(s => s.SnapshotType == "RecordingWindow"),
                InstantEventCount = snapshots.Count(s => s.SnapshotType == "Instant"),
                AlarmCount = snapshots.Count(s => s.EventType.Contains("Alarm") ||
                                                             s.EventType.Contains("SafetyLimit"))
            };

            return new ProductTraceReport
            {
                ProductId = product.Id,
                ProductCode = product.ProductCode ?? "",
                ProductTypeName = productTypeName,
                Status = product.Status,
                StartTime = product.StartTime,
                EndTime = product.EndTime,
                CreatedAt = product.CreatedAt,
                TotalDurationSeconds = product.EndTime.HasValue && product.StartTime.HasValue
                    ? (product.EndTime.Value - product.StartTime.Value).TotalSeconds
                    : null,
                Attributes = attributes,
                Sessions = sessions,
                Snapshots = snapshots,
                Timeline = timeline,
                Summary = summary
            };
        }

        // ================================================================
        // GetTimeSeriesDataAsync
        // ================================================================

        public async Task<TimeSeriesQueryResult> GetTimeSeriesDataAsync(
    long productId,
    DateTime? startTime = null,
    DateTime? endTime = null,
    List<string>? signalNames = null,
    string? aggregateWindow = null,
    int maxPoints = 5000,
    CancellationToken ct = default)
        {
            // ==================== 参数防护 ====================
            maxPoints = Math.Clamp(maxPoints, 100, 20000);

            // 1. 获取产品关联的 SessionIds 和 SnapshotIds
            var sessionIds = await _dbContext.ProductionCycleSessions
                .AsNoTracking()
                .Where(s => s.ProductId == productId)
                .Select(s => s.SessionId)
                .ToListAsync(ct);

            var snapshotIds = await _dbContext.EventSnapshots
                .AsNoTracking()
                .Where(s => s.ProductId == productId)
                .Select(s => s.Id.ToString())
                .ToListAsync(ct);

            var result = new TimeSeriesQueryResult
            {
                SessionIds = sessionIds,
                SnapshotIds = snapshotIds
            };

            if (!sessionIds.Any() && !snapshotIds.Any())
            {
                _logger.LogWarning(
                    "产品 {ProductId} 未关联任何会话或快照，无法查询时序数据", productId);
                return result;
            }

            if (_influxClient == null)
            {
                _logger.LogWarning("InfluxDBClient 未配置，无法查询时序数据");
                return result;
            }

            // ==================== 时间范围处理 ====================
            if (!startTime.HasValue || !endTime.HasValue)
            {
                var product = await _dbContext.Products
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == productId, ct);

                startTime ??= product?.StartTime ?? product?.CreatedAt ?? DateTime.UtcNow.AddHours(-1);
                endTime ??= product?.EndTime ?? DateTime.UtcNow;
            }

            var startUtc = startTime.Value.Kind == DateTimeKind.Utc
                ? startTime.Value
                : startTime.Value.ToUniversalTime();

            var endUtc = endTime.Value.Kind == DateTimeKind.Utc
                ? endTime.Value
                : endTime.Value.ToUniversalTime();

            // 时间范围不能超过 24 小时（防止误操作）
            if ((endUtc - startUtc).TotalHours > 24)
            {
                _logger.LogWarning(
                    "查询时间范围超过 24 小时，自动截断为查询结束前 24 小时，ProductId={ProductId}",
                    productId);
                startUtc = endUtc.AddHours(-24);
            }

            // ==================== 自动推荐聚合窗口 ====================
            var querySpanMinutes = (endUtc - startUtc).TotalMinutes;
            var resolvedAggregate = ResolveAggregateWindow(aggregateWindow, querySpanMinutes);

            result.IsAggregated = resolvedAggregate != null;
            result.AggregateWindow = resolvedAggregate;
            result.QueryRangeUtc = $"{startUtc:yyyy-MM-ddTHH:mm:ssZ} ~ {endUtc:yyyy-MM-ddTHH:mm:ssZ}";

            _logger.LogInformation(
                "产品追溯时序查询开始 ProductId={ProductId} | " +
                "时间范围={Start}~{End} | 时长={Span:F1}min | " +
                "聚合窗口={Agg} | 最大点数={Max}",
                productId,
                startUtc.ToString("HH:mm:ss"),
                endUtc.ToString("HH:mm:ss"),
                querySpanMinutes,
                resolvedAggregate ?? "原始",
                maxPoints);

            // ==================== 构建 Flux OR 过滤 ====================
            var orFilters = new List<string>();
            foreach (var sid in sessionIds) orFilters.Add($"r.session_id == \"{sid}\"");
            foreach (var snapId in snapshotIds) orFilters.Add($"r.snapshot_id == \"{snapId}\"");
            var orCondition = string.Join("\n      or ", orFilters);

            // ==================== 构建 Flux 查询 ====================
            string fluxQuery;

            if (resolvedAggregate != null)
            {
                // ── 聚合查询（推荐用于长时间范围） ──────────────────────
                fluxQuery = $@"
from(bucket: ""{_influxOptions?.Bucket ?? "robot_data"}"")
  |> range(
      start: {startUtc:yyyy-MM-ddTHH:mm:ss.fffZ},
      stop:  {endUtc:yyyy-MM-ddTHH:mm:ss.fffZ}
  )
  |> filter(fn: (r) => r._measurement == ""robot_signal"")
  |> filter(fn: (r) =>
      {orCondition}
  )
  |> filter(fn: (r) => r._field == ""value"")";

                if (signalNames != null && signalNames.Any())
                {
                    var signalFilter = string.Join(" or ",
                        signalNames.Select(s => $"r.signal_name == \"{s}\""));
                    fluxQuery += $"\n  |> filter(fn: (r) => {signalFilter})";
                }

                fluxQuery += $@"
  |> aggregateWindow(
      every: {resolvedAggregate},
      fn: mean,
      createEmpty: false
  )
  |> keep(columns: [""_time"", ""device_name"", ""signal_name"", ""_value"",
                    ""session_id"", ""snapshot_id""])
  |> sort(columns: [""_time""])
  |> limit(n: {maxPoints})";
            }
            else
            {
                // ── 原始数据查询（仅用于短时间范围） ────────────────────
                fluxQuery = $@"
from(bucket: ""{_influxOptions?.Bucket ?? "robot_data"}"")
  |> range(
      start: {startUtc:yyyy-MM-ddTHH:mm:ss.fffZ},
      stop:  {endUtc:yyyy-MM-ddTHH:mm:ss.fffZ}
  )
  |> filter(fn: (r) => r._measurement == ""robot_signal"")
  |> filter(fn: (r) =>
      {orCondition}
  )";

                if (signalNames != null && signalNames.Any())
                {
                    var signalFilter = string.Join(" or ",
                        signalNames.Select(s => $"r.signal_name == \"{s}\""));
                    fluxQuery += $"\n  |> filter(fn: (r) => {signalFilter})";
                }

                fluxQuery += $@"
  |> keep(columns: [""_time"", ""device_name"", ""signal_name"", ""_value"",
                    ""is_alarm"", ""session_id"", ""snapshot_id""])
  |> sort(columns: [""_time""])
  |> limit(n: {maxPoints})";
            }

            _logger.LogDebug("Flux 查询语句:\n{FluxQuery}", fluxQuery);

            // ==================== 执行查询（带超时保护） ====================
            var dataPoints = new List<TimeSeriesDataPointDto>();

            // 超时时间：最多等待 30 秒
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            try
            {
                var queryApi = _influxClient.GetQueryApi();
                var org = _influxOptions?.Organization ?? "fanuc";
                var tables = await queryApi.QueryAsync(fluxQuery, org, linkedCts.Token);

                foreach (var table in tables)
                {
                    foreach (var record in table.Records)
                    {
                        dataPoints.Add(new TimeSeriesDataPointDto
                        {
                            Time = record.GetTime()?.ToDateTimeUtc() ?? DateTime.UtcNow,
                            DeviceName = record.GetValueByKey("device_name")?.ToString() ?? "",
                            SignalName = record.GetValueByKey("signal_name")?.ToString() ?? "",
                            Value = record.GetValue(),
                            IsAlarm = record.GetValueByKey("is_alarm")?.ToString()?.ToLower() == "true",
                            SessionId = record.GetValueByKey("session_id")?.ToString(),
                            SnapshotId = record.GetValueByKey("snapshot_id")?.ToString()
                        });
                    }
                }

                // 检查是否达到 limit 上限（可能被截断）
                result.IsTruncated = dataPoints.Count >= maxPoints;

                _logger.LogInformation(
                    "产品追溯时序查询完成 ProductId={ProductId} | " +
                    "数据点数={Count} | 是否截断={Truncated} | 是否聚合={Aggregated}",
                    productId, dataPoints.Count, result.IsTruncated, result.IsAggregated);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
            {
                _logger.LogError(
                    "查询 InfluxDB 超时（30s），ProductId={ProductId}，" +
                    "建议缩小时间范围或增大聚合窗口", productId);

                throw new TimeoutException(
                    "InfluxDB 查询超时（30秒），请缩小时间范围或传入 aggregateWindow 参数进行聚合" +
                    "（如 aggregateWindow=1m）");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "查询 InfluxDB 时序数据失败，ProductId={ProductId}", productId);
                throw;
            }

            result.PointCount = dataPoints.Count;
            result.DataPoints = dataPoints;
            return result;
        }

        /// <summary>
        /// 根据时间范围自动推荐聚合窗口
        /// </summary>
        /// <param name="userSpecified">用户指定的窗口（优先使用）</param>
        /// <param name="querySpanMinutes">查询时间跨度（分钟）</param>
        private static string? ResolveAggregateWindow(string? userSpecified, double querySpanMinutes)
        {
            // 用户已指定 → 直接使用
            if (!string.IsNullOrWhiteSpace(userSpecified))
            {
                // 白名单校验，防止注入
                var allowed = new[] { "5s", "10s", "30s", "1m", "5m", "10m", "30m", "1h" };
                return allowed.Contains(userSpecified) ? userSpecified : "1m"; // 非法值默认 1m
            }

            // 未指定 → 根据时间范围自动推荐
            // 原则：目标控制在 ~2000 个聚合桶以内，采集间隔约 500ms
            return querySpanMinutes switch
            {
                <= 2 => null,     //  2分钟以内：返回原始数据
                <= 10 => "5s",     // 10分钟以内：每5秒一个点
                <= 30 => "10s",    // 30分钟以内：每10秒一个点
                <= 60 => "30s",    //  1小时以内：每30秒一个点
                <= 240 => "1m",     //  4小时以内：每1分钟一个点
                <= 720 => "5m",     // 12小时以内：每5分钟一个点
                _ => "10m"     //  超过12小时：每10分钟一个点
            };
        }



        // ================================================================
        // 私有辅助方法
        // ================================================================

        /// <summary>
        /// 构建产品生命周期时间线
        /// </summary>
        private static List<TraceTimelineEvent> BuildTimeline(
            Data.Entities.Product product,
            List<SessionSummaryDto> sessions,
            List<SnapshotSummaryDto> snapshots)
        {
            var timeline = new List<TraceTimelineEvent>();

            // ── 产品级事件 ──────────────────────────────────
            timeline.Add(new TraceTimelineEvent
            {
                Timestamp = product.CreatedAt,
                EventType = "ProductCreated",
                Description = $"产品创建，初始状态: {product.Status}",
                Source = "Product"
            });

            if (product.StartTime.HasValue)
            {
                timeline.Add(new TraceTimelineEvent
                {
                    Timestamp = product.StartTime.Value,
                    EventType = "ProductStarted",
                    Description = "产品开始加工",
                    Source = "Product"
                });
            }

            if (product.EndTime.HasValue)
            {
                timeline.Add(new TraceTimelineEvent
                {
                    Timestamp = product.EndTime.Value,
                    EventType = "ProductFinished",
                    Description = $"产品加工结束，最终状态: {product.Status}",
                    Source = "Product"
                });
            }

            // ── 主会话事件 ──────────────────────────────────
            foreach (var s in sessions)
            {
                timeline.Add(new TraceTimelineEvent
                {
                    Timestamp = s.StartTime,
                    EventType = "SessionStarted",
                    Description = $"设备 [{s.DeviceName}] 主会话开始" +
                                  (string.IsNullOrEmpty(s.StartTriggerSignal)
                                      ? ""
                                      : $"，触发信号: {s.StartTriggerSignal}"),
                    Source = "Session",
                    ReferenceId = s.SessionId
                });

                if (s.EndTime.HasValue)
                {
                    timeline.Add(new TraceTimelineEvent
                    {
                        Timestamp = s.EndTime.Value,
                        EventType = "SessionEnded",
                        Description = $"设备 [{s.DeviceName}] 主会话结束" +
                                      $"，状态: {s.Status}" +
                                      $"，耗时: {s.DurationSeconds:F0}s",
                        Source = "Session",
                        ReferenceId = s.SessionId
                    });
                }
            }

            // ── 快照与窗口事件 ──────────────────────────────
            foreach (var snap in snapshots)
            {
                timeline.Add(new TraceTimelineEvent
                {
                    Timestamp = snap.StartTimestamp,
                    EventType = snap.SnapshotType == "RecordingWindow"
                        ? "RecordingWindowStarted"
                        : $"InstantEvent_{snap.EventType}",
                    Description = snap.Description
                                  ?? $"事件: {snap.EventType}" +
                                     (string.IsNullOrEmpty(snap.TriggerSignalName)
                                         ? ""
                                         : $"，触发信号: {snap.TriggerSignalName}"),
                    Source = "Snapshot",
                    ReferenceId = snap.Id.ToString()
                });

                if (snap.SnapshotType == "RecordingWindow" && snap.EndTimestamp.HasValue)
                {
                    timeline.Add(new TraceTimelineEvent
                    {
                        Timestamp = snap.EndTimestamp.Value,
                        EventType = "RecordingWindowEnded",
                        Description = $"录制窗口结束" +
                                      $"，耗时: {snap.DurationSeconds}s" +
                                      (snap.HasSnapshotData ? "，已归档" : "，未归档"),
                        Source = "Snapshot",
                        ReferenceId = snap.Id.ToString()
                    });
                }
            }

            // 按时间升序排列
            return timeline.OrderBy(t => t.Timestamp).ToList();
        }
    }
}