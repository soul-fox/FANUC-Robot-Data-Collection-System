using System.Diagnostics;
using System.Threading.Channels;
using FanucDataCollector.Services.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// 异步入队的时序写入装饰器：采集环只负责入队，后台线程真正写 Influx，避免写库拖死采集周期。
    /// </summary>
    public sealed class QueuedTimeSeriesWriter : ITimeSeriesWriter, IHostedService, IDisposable
    {
        private readonly InfluxDbWriter _inner;
        private readonly HealthMetricsService _healthMetrics;
        private readonly ILogger<QueuedTimeSeriesWriter> _logger;
        private readonly Channel<WriteBatch> _channel;
        private readonly int _capacity;
        private CancellationTokenSource? _cts;
        private Task? _worker;
        private long _droppedBatches;
        private long _pendingBatches;

        public QueuedTimeSeriesWriter(
            InfluxDbWriter inner,
            HealthMetricsService healthMetrics,
            IOptions<InfluxDBOptions> options,
            ILogger<QueuedTimeSeriesWriter> logger)
        {
            _inner = inner;
            _healthMetrics = healthMetrics;
            _logger = logger;

            _capacity = Math.Max(8, options.Value.WriteOptions.QueueCapacity);
            _channel = Channel.CreateBounded<WriteBatch>(new BoundedChannelOptions(_capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        }

        /// <summary>当前排队中的批次数量（近似）。</summary>
        public long PendingBatches => Interlocked.Read(ref _pendingBatches);

        public Task WritePointAsync(TimeSeriesPoint point, CancellationToken cancellationToken = default)
        {
            return EnqueueAsync(new[] { point }, cancellationToken);
        }

        public Task WritePointsAsync(IEnumerable<TimeSeriesPoint> points, CancellationToken cancellationToken = default)
        {
            var list = points as IList<TimeSeriesPoint> ?? points.ToList();
            if (list.Count == 0)
                return Task.CompletedTask;

            return EnqueueAsync(list, cancellationToken);
        }

        /// <summary>等待队列排空（优雅关闭用）。</summary>
        public async Task FlushAsync(CancellationToken cancellationToken = default)
        {
            var spin = Stopwatch.StartNew();
            while (Interlocked.Read(ref _pendingBatches) > 0 && spin.Elapsed < TimeSpan.FromSeconds(30))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task EnqueueAsync(IList<TimeSeriesPoint> points, CancellationToken cancellationToken)
        {
            var batch = new WriteBatch(points, ExtractDeviceName(points));

            // 短超时入队：队列满时尽快失败，避免采集环无限阻塞
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(TimeSpan.FromSeconds(2));

            try
            {
                await _channel.Writer.WriteAsync(batch, linked.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _pendingBatches);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref _droppedBatches);
                _logger.LogWarning(
                    "Influx 写入队列已满（容量 {Capacity}，已丢弃累计 {Dropped} 批），本次丢弃 {Count} 条 → Device={Device}",
                    _capacity, Interlocked.Read(ref _droppedBatches), points.Count, batch.DeviceName);

                if (!string.IsNullOrEmpty(batch.DeviceName))
                    _healthMetrics.RecordWriteFailure(batch.DeviceName, points.Count);

                throw new TimeoutException(
                    $"Influx 写入队列已满（容量 {_capacity}），采集侧未阻塞等待");
            }
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _worker = Task.Run(() => ProcessQueueAsync(_cts.Token), CancellationToken.None);
            _logger.LogInformation("QueuedTimeSeriesWriter 已启动，队列容量={Capacity}", _capacity);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _channel.Writer.TryComplete();
            try
            {
                await FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // ignore
            }

            _cts?.Cancel();
            if (_worker != null)
            {
                try { await _worker.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }

            _logger.LogInformation("QueuedTimeSeriesWriter 已停止");
        }

        private async Task ProcessQueueAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var batch in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        await _inner.WritePointsAsync(batch.Points, stoppingToken).ConfigureAwait(false);
                        sw.Stop();

                        _logger.LogInformation(
                            "批量写入 InfluxDB 成功 → 本次共 {Count} 条数据，耗时 {ElapsedMs}ms，队列剩余约 {Pending} 批",
                            batch.Points.Count, sw.ElapsedMilliseconds, Math.Max(0, Interlocked.Read(ref _pendingBatches) - 1));

                        if (!string.IsNullOrEmpty(batch.DeviceName))
                        {
                            _healthMetrics.RecordWriteSuccess(
                                batch.DeviceName,
                                batch.Points.Count,
                                sw.Elapsed.TotalMilliseconds);
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        if (!string.IsNullOrEmpty(batch.DeviceName))
                            _healthMetrics.RecordWriteFailure(batch.DeviceName, batch.Points.Count);
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "后台写入 InfluxDB 失败，丢弃 {Count} 条 → Device={Device}",
                            batch.Points.Count, batch.DeviceName);

                        if (!string.IsNullOrEmpty(batch.DeviceName))
                            _healthMetrics.RecordWriteFailure(batch.DeviceName, batch.Points.Count);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pendingBatches);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // shutdown
            }
        }

        private static string ExtractDeviceName(IList<TimeSeriesPoint> points)
        {
            if (points.Count == 0) return string.Empty;
            return points[0].Tags.TryGetValue("device_name", out var name) ? name : string.Empty;
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            // InfluxDbWriter 由 DI 容器释放，此处不重复 Dispose
        }

        private sealed record WriteBatch(IList<TimeSeriesPoint> Points, string DeviceName);
    }
}
