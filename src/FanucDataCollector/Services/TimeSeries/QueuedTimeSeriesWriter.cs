using System.Diagnostics;
using System.Threading.Channels;
using FanucDataCollector.Services.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// 异步入队的时序写入装饰器：采集环只负责入队，后台线程真正写 Influx。
    /// 批次数 + 点数双限；写失败有限重入队、熔断降采样、满/超限落 spool 并回灌。
    /// </summary>
    public sealed class QueuedTimeSeriesWriter : ITimeSeriesWriter, IHostedService, IDisposable
    {
        private readonly InfluxDbWriter _inner;
        private readonly InfluxWriteSpool _spool;
        private readonly HealthMetricsService _healthMetrics;
        private readonly ILogger<QueuedTimeSeriesWriter> _logger;
        private readonly Channel<WriteBatch> _channel;
        private readonly int _capacity;
        private readonly int _maxPendingPoints;
        private readonly int _maxRequeueAttempts;
        private readonly int _circuitFailureThreshold;
        private readonly TimeSpan _circuitOpenDuration;
        private readonly int _downsampleEveryN;

        private CancellationTokenSource? _cts;
        private Task? _worker;
        private long _droppedBatches;
        private long _pendingBatches;
        private long _pendingPoints;
        private long _spooledBatches;
        private long _requeuedBatches;
        private long _downsampledBatches;

        private int _consecutiveFailures;
        private long _circuitOpenUntilTicks; // DateTime.UtcNow.Ticks，0=关闭

        public QueuedTimeSeriesWriter(
            InfluxDbWriter inner,
            InfluxWriteSpool spool,
            HealthMetricsService healthMetrics,
            IOptions<InfluxDBOptions> options,
            ILogger<QueuedTimeSeriesWriter> logger)
        {
            _inner = inner;
            _spool = spool;
            _healthMetrics = healthMetrics;
            _logger = logger;

            var wo = options.Value.WriteOptions;
            _capacity = Math.Max(8, wo.QueueCapacity);
            _maxPendingPoints = wo.MaxPendingPoints; // ≤0 = 不按点数限
            _maxRequeueAttempts = Math.Max(0, wo.MaxRequeueAttempts);
            _circuitFailureThreshold = Math.Max(1, wo.CircuitBreakerFailureThreshold);
            _circuitOpenDuration = TimeSpan.FromSeconds(Math.Max(1, wo.CircuitBreakerOpenSeconds));
            _downsampleEveryN = Math.Max(1, wo.DownsampleEveryN);

            _channel = Channel.CreateBounded<WriteBatch>(new BoundedChannelOptions(_capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        }

        /// <summary>当前排队中的批次数量（近似）。</summary>
        public long PendingBatches => Interlocked.Read(ref _pendingBatches);

        /// <summary>当前排队中的点数（近似）。</summary>
        public long PendingPoints => Interlocked.Read(ref _pendingPoints);

        public int MaxPendingPoints => _maxPendingPoints;
        public int QueueCapacity => _capacity;

        public long DroppedBatches => Interlocked.Read(ref _droppedBatches);
        public long SpooledBatches => Interlocked.Read(ref _spooledBatches);
        public long DownsampledBatches => Interlocked.Read(ref _downsampledBatches);

        public bool IsCircuitOpen => IsCircuitOpenNow();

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

        /// <summary>等待队列排空（优雅关闭用；不含 spool 回灌完成保证）。</summary>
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
            var deviceName = ExtractDeviceName(points);
            var toEnqueue = points;

            if (IsCircuitOpenNow() && _downsampleEveryN > 1 && points.Count > 1)
            {
                toEnqueue = Downsample(points, _downsampleEveryN);
                Interlocked.Increment(ref _downsampledBatches);
                _logger.LogDebug(
                    "Influx 熔断打开，降采样入队 {Kept}/{Original} → Device={Device}",
                    toEnqueue.Count, points.Count, deviceName);
            }

            var batch = new WriteBatch(toEnqueue, deviceName, Attempt: 0);

            // 点数超限：直接 spool，避免慢写时堆里堆几十万点对象
            if (_maxPendingPoints > 0
                && Interlocked.Read(ref _pendingPoints) + toEnqueue.Count > _maxPendingPoints)
            {
                _logger.LogWarning(
                    "Influx 待写点数将超限（pending≈{Pending}+{Add} > {Max}），本批落 spool → Device={Device}",
                    Interlocked.Read(ref _pendingPoints), toEnqueue.Count, _maxPendingPoints, deviceName);
                if (TrySpool(batch))
                    return;

                Interlocked.Increment(ref _droppedBatches);
                if (!string.IsNullOrEmpty(deviceName))
                    _healthMetrics.RecordWriteFailure(deviceName, toEnqueue.Count);
                throw new TimeoutException(
                    $"Influx 待写点数超限（MaxPendingPoints={_maxPendingPoints}），且本地 spool 不可用");
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(TimeSpan.FromSeconds(2));

            try
            {
                await _channel.Writer.WriteAsync(batch, linked.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _pendingBatches);
                Interlocked.Add(ref _pendingPoints, toEnqueue.Count);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 队列满：优先落 spool，避免采集环丢点 / 触发熔断误伤
                if (TrySpool(batch))
                    return;

                Interlocked.Increment(ref _droppedBatches);
                _logger.LogWarning(
                    "Influx 写入队列已满且 spool 失败（容量 {Capacity}，已丢弃累计 {Dropped} 批），本次丢弃 {Count} 条 → Device={Device}",
                    _capacity, Interlocked.Read(ref _droppedBatches), toEnqueue.Count, deviceName);

                if (!string.IsNullOrEmpty(deviceName))
                    _healthMetrics.RecordWriteFailure(deviceName, toEnqueue.Count);

                throw new TimeoutException(
                    $"Influx 写入队列已满（容量 {_capacity}），且本地 spool 不可用");
            }
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _worker = Task.Run(() => ProcessQueueAsync(_cts.Token), CancellationToken.None);
            _logger.LogInformation(
                "QueuedTimeSeriesWriter 已启动，批容量={Capacity}，点上限={MaxPoints}，MaxRequeue={Requeue}，Spool={Spool}",
                _capacity,
                _maxPendingPoints > 0 ? _maxPendingPoints.ToString() : "不限",
                _maxRequeueAttempts,
                _spool.Enabled);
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
                try
                {
                    // 等 worker 退出后再排空（Channel SingleReader，避免并发 TryRead）
                    var done = await Task.WhenAny(
                            _worker,
                            Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None))
                        .ConfigureAwait(false);
                    if (done != _worker)
                    {
                        _logger.LogWarning(
                            "QueuedTimeSeriesWriter worker 未在 10s 内退出；仍排空 channel（worker 应已不再读队列）");
                    }
                }
                catch (OperationCanceledException) { }
            }

            // Flush 超时后仍留在 channel 里的批次：落 spool，避免停机抖动丢点
            var drained = DrainRemainingToSpool();
            if (drained.Batches > 0)
            {
                _logger.LogWarning(
                    "QueuedTimeSeriesWriter 停机排空：剩余 {Batches} 批 / {Points} 点已落 spool（失败丢弃 {Dropped} 批）",
                    drained.Batches, drained.Points, drained.Dropped);
            }

            _logger.LogInformation(
                "QueuedTimeSeriesWriter 已停止（spool 剩余约 {SpoolFiles} 个文件）",
                _spool.PendingFileCount);
        }

        /// <summary>将 channel 中未写出的批次尽量落 spool（worker 已停后再调用）。</summary>
        private (int Batches, int Points, int Dropped) DrainRemainingToSpool()
        {
            var batches = 0;
            var points = 0;
            var dropped = 0;

            while (_channel.Reader.TryRead(out var batch))
            {
                Interlocked.Decrement(ref _pendingBatches);
                Interlocked.Add(ref _pendingPoints, -batch.Points.Count);

                if (TrySpool(batch))
                {
                    batches++;
                    points += batch.Points.Count;
                }
                else
                {
                    dropped++;
                    Interlocked.Increment(ref _droppedBatches);
                    if (!string.IsNullOrEmpty(batch.DeviceName))
                        _healthMetrics.RecordWriteFailure(batch.DeviceName, batch.Points.Count);
                }
            }

            return (batches, points, dropped);
        }

        private async Task ProcessQueueAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    WriteBatch? batch = null;

                    // 优先处理内存队列；空闲时回灌 spool
                    using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                    {
                        waitCts.CancelAfter(TimeSpan.FromSeconds(2));
                        try
                        {
                            if (await _channel.Reader.WaitToReadAsync(waitCts.Token).ConfigureAwait(false))
                            {
                                if (_channel.Reader.TryRead(out var item))
                                    batch = item;
                            }
                        }
                        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                        {
                            // 超时：尝试 spool 回灌
                        }
                    }

                    if (batch != null)
                    {
                        await ProcessOneBatchAsync(batch, stoppingToken).ConfigureAwait(false);
                        continue;
                    }

                    if (!IsCircuitOpenNow())
                        await TryReplayOneSpoolAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // shutdown
            }
        }

        private async Task ProcessOneBatchAsync(WriteBatch batch, CancellationToken stoppingToken)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await _inner.WritePointsAsync(batch.Points, stoppingToken).ConfigureAwait(false);
                sw.Stop();

                OnWriteSuccess();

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

                // 写通后顺带回灌一批 spool，避免只积压不消化
                if (!IsCircuitOpenNow())
                    await TryReplayOneSpoolAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                if (!string.IsNullOrEmpty(batch.DeviceName))
                    _healthMetrics.RecordWriteFailure(batch.DeviceName, batch.Points.Count);
                // 关停时尽量落 spool，下次启动可回灌
                TrySpool(batch);
            }
            catch (Exception ex)
            {
                OnWriteFailure();

                _logger.LogError(ex,
                    "后台写入 InfluxDB 失败（Attempt={Attempt}/{Max}）→ Device={Device}, Count={Count}",
                    batch.Attempt, _maxRequeueAttempts, batch.DeviceName, batch.Points.Count);

                if (!await TryRecoverBatchAsync(batch).ConfigureAwait(false))
                {
                    Interlocked.Increment(ref _droppedBatches);
                    _logger.LogError(
                        "Influx 批次无法重入队且 spool 失败，丢弃 {Count} 条 → Device={Device}",
                        batch.Points.Count, batch.DeviceName);

                    if (!string.IsNullOrEmpty(batch.DeviceName))
                        _healthMetrics.RecordWriteFailure(batch.DeviceName, batch.Points.Count);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _pendingBatches);
                Interlocked.Add(ref _pendingPoints, -batch.Points.Count);
            }
        }

        private Task<bool> TryRecoverBatchAsync(WriteBatch batch)
        {
            if (batch.Attempt < _maxRequeueAttempts)
            {
                var next = batch with { Attempt = batch.Attempt + 1 };
                // 重入队也受点数上限约束，超了改 spool
                if (_maxPendingPoints > 0
                    && Interlocked.Read(ref _pendingPoints) + next.Points.Count > _maxPendingPoints)
                {
                    return Task.FromResult(TrySpool(batch));
                }

                if (_channel.Writer.TryWrite(next))
                {
                    Interlocked.Increment(ref _pendingBatches);
                    Interlocked.Add(ref _pendingPoints, next.Points.Count);
                    Interlocked.Increment(ref _requeuedBatches);
                    _logger.LogWarning(
                        "Influx 写失败已重入队 Attempt={Attempt}，Count={Count} → Device={Device}",
                        next.Attempt, next.Points.Count, next.DeviceName);
                    return Task.FromResult(true);
                }
            }

            return Task.FromResult(TrySpool(batch));
        }

        private async Task<bool> TryReplayOneSpoolAsync(CancellationToken stoppingToken)
        {
            if (!_spool.Enabled)
                return false;

            if (!_spool.TryTakeOldest(out var filePath, out var deviceName, out var points))
                return false;

            try
            {
                stoppingToken.ThrowIfCancellationRequested();
                var sw = Stopwatch.StartNew();
                await _inner.WritePointsAsync(points, stoppingToken).ConfigureAwait(false);
                sw.Stop();

                _spool.Delete(filePath);
                OnWriteSuccess();

                _logger.LogInformation(
                    "Influx spool 回灌成功 → {Count} 条，耗时 {ElapsedMs}ms，Device={Device}，剩余约 {Left} 文件",
                    points.Count, sw.ElapsedMilliseconds, deviceName, _spool.PendingFileCount);

                if (!string.IsNullOrEmpty(deviceName))
                    _healthMetrics.RecordWriteSuccess(deviceName, points.Count, sw.Elapsed.TotalMilliseconds);

                return true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // 文件仍保留，下次再灌
                return false;
            }
            catch (Exception ex)
            {
                OnWriteFailure();
                _logger.LogWarning(ex,
                    "Influx spool 回灌失败，保留文件稍后重试 → Device={Device}, File={File}",
                    deviceName, Path.GetFileName(filePath));
                return false;
            }
        }

        private bool TrySpool(WriteBatch batch)
        {
            if (!_spool.TryAppend(batch.DeviceName, batch.Points))
                return false;

            Interlocked.Increment(ref _spooledBatches);
            return true;
        }

        private void OnWriteSuccess()
        {
            Interlocked.Exchange(ref _consecutiveFailures, 0);
            Interlocked.Exchange(ref _circuitOpenUntilTicks, 0);
        }

        private void OnWriteFailure()
        {
            var failures = Interlocked.Increment(ref _consecutiveFailures);
            if (failures < _circuitFailureThreshold)
                return;

            var until = DateTime.UtcNow.Add(_circuitOpenDuration).Ticks;
            Interlocked.Exchange(ref _circuitOpenUntilTicks, until);
            _logger.LogWarning(
                "Influx 写入熔断打开 {Seconds}s（连续失败 {Failures} 次），入队将降采样 1/{N}",
                _circuitOpenDuration.TotalSeconds, failures, _downsampleEveryN);
        }

        private bool IsCircuitOpenNow()
        {
            var until = Interlocked.Read(ref _circuitOpenUntilTicks);
            if (until <= 0)
                return false;

            if (DateTime.UtcNow.Ticks >= until)
            {
                Interlocked.CompareExchange(ref _circuitOpenUntilTicks, 0, until);
                Interlocked.Exchange(ref _consecutiveFailures, 0);
                _logger.LogInformation("Influx 写入熔断已到期关闭");
                return false;
            }

            return true;
        }

        private static IList<TimeSeriesPoint> Downsample(IList<TimeSeriesPoint> points, int everyN)
        {
            var kept = new List<TimeSeriesPoint>((points.Count / everyN) + 2);
            for (var i = 0; i < points.Count; i += everyN)
                kept.Add(points[i]);

            var last = points[points.Count - 1];
            if (!ReferenceEquals(kept[kept.Count - 1], last))
                kept.Add(last);

            return kept;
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
        }

        private sealed record WriteBatch(IList<TimeSeriesPoint> Points, string DeviceName, int Attempt);
    }
}
