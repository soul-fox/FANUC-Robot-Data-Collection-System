using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using InfluxDB.Client;
using InfluxDB.Client.Api.Domain;
using InfluxDB.Client.Writes;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.TimeSeries
{
    public class InfluxDbWriter : ITimeSeriesWriter,IDisposable
    {
        private readonly InfluxDBClient _client;
        private readonly string _bucket;
        private readonly WriteApiAsync _writeApiAsync;
        private readonly int _maxRetries;      // 从配置读取
        private readonly ILogger<InfluxDbWriter> _logger;   //日志

        public InfluxDbWriter(IOptions<InfluxDBOptions> options,
            ILogger<InfluxDbWriter> logger)
        {
            _logger = logger;

            var config = options.Value;

            // ==================== 推荐的初始化方式 ====================
            var clientOptions = new InfluxDBClientOptions(config.Url)
            {
                Token = config.Token,
                Org = config.Organization          // ← 关键：在这里设置 Organization
            };

            _client = new InfluxDBClient(clientOptions);
            _bucket = config.Bucket;
            _maxRetries = config.WriteOptions.MaxRetries;    //保存重试次数

            // WriteOptions 新写法
            var writeOptions = new WriteOptions
            {
                BatchSize = config.WriteOptions.BatchSize,
                FlushInterval = config.WriteOptions.FlushIntervalMs,
                MaxRetries = config.WriteOptions.MaxRetries
            };

            _writeApiAsync = _client.GetWriteApiAsync();
        }

        // ==================== 单点写入 ====================
        public async Task WritePointAsync(
            TimeSeriesPoint point,
            CancellationToken cancellationToken = default)
        {
            var dataPoint = BuildDataPoint(point);
            await ExecuteWithRetryAsync(
                () => _writeApiAsync.WritePointAsync(dataPoint, _bucket),
                pointCount: 1,
                cancellationToken);
        }

        // ==================== 批量写入 ====================
        public async Task WritePointsAsync(
            IEnumerable<TimeSeriesPoint> points,
            CancellationToken cancellationToken = default)
        {
            // 先转换好，避免重试时重复转换
            var dataPoints = BuildDataPoints(points);

            await ExecuteWithRetryAsync(
                () => _writeApiAsync.WritePointsAsync(dataPoints, _bucket),
                pointCount: dataPoints.Count,
                cancellationToken);
        }

        // ==================== 核心重试逻辑 ====================
        /// <summary>
        /// 带重试的执行器（指数退避）
        /// </summary>
        /// <param name="action">实际写入操作</param>
        /// <param name="pointCount">本次写入的数据条数（仅用于日志）</param>
        /// <param name="cancellationToken">取消令牌</param>
        private async Task ExecuteWithRetryAsync(
            Func<Task> action,
            int pointCount,
            CancellationToken cancellationToken)
        {
            int attempt = 0;

            while (true)
            {
                try
                {
                    await action();

                    // 重试后写入成功，记录恢复日志
                    if (attempt > 0)
                    {
                        _logger.LogInformation(
                            "InfluxDB 写入恢复成功，第 {Attempt} 次重试后成功，共 {Count} 条数据",
                            attempt, pointCount);
                    }

                    return; // 写入成功，直接返回
                }
                catch (OperationCanceledException)
                {
                    // 服务正在关闭，不重试，直接抛出
                    _logger.LogWarning("InfluxDB 写入因服务停止而取消，丢弃 {Count} 条数据", pointCount);
                    throw;
                }
                catch (Exception ex) when (attempt < _maxRetries)
                {
                    attempt++;

                    // 指数退避：1s → 2s → 4s → 最大 16s
                    int delayMs = (int)Math.Min(1000 * Math.Pow(2, attempt - 1), 16000);

                    _logger.LogWarning(
                        "InfluxDB 写入失败（{Count} 条数据），{Delay}ms 后进行第 {Attempt}/{Max} 次重试。原因: {Message}",
                        pointCount, delayMs, attempt, _maxRetries, ex.Message);

                    await Task.Delay(delayMs, cancellationToken);
                }
                catch (Exception ex)
                {
                    // 重试次数耗尽，记录错误，抛出异常由上层处理
                    _logger.LogError(ex,
                        "InfluxDB 写入最终失败，已重试 {MaxRetries} 次，丢弃 {Count} 条数据。原因: {Message}",
                        _maxRetries, pointCount, ex.Message);
                    throw;
                }
            }
        }

        // ==================== 私有：构建单个 PointData ====================
        private static PointData BuildDataPoint(TimeSeriesPoint point)
        {
            var dp = PointData
                .Measurement(point.Measurement)
                .Timestamp(point.Timestamp, WritePrecision.Ns);

            foreach (var tag in point.Tags)
                dp = dp.Tag(tag.Key, tag.Value);

            foreach (var field in point.Fields)
                dp = dp.Field(field.Key, field.Value);

            return dp;
        }

        // ==================== 私有：构建批量 PointData ====================
        private static List<PointData> BuildDataPoints(IEnumerable<TimeSeriesPoint> points)
        {
            return points.Select(BuildDataPoint).ToList();
        }

        public void Dispose()
        {
            _client?.Dispose();
        }
    }
}
