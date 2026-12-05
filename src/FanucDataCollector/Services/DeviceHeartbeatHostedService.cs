using System.Collections.Concurrent;
using FanucDataCollector.Data;
using FanucDataCollector.Options;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services
{
    /// <summary>
    /// 设备级心跳：
    /// 1) 独立写通道（与采集连接隔离，互不阻塞）；
    /// 2) 每设备独立墙钟对齐调度——配置 N ms 则按 N ms 节拍触发；在途未完成则跳拍、不排队、周期不漂移。
    /// </summary>
    public sealed class DeviceHeartbeatHostedService : BackgroundService
    {
        private static readonly TimeSpan ConfigReloadInterval = TimeSpan.FromSeconds(3);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly DeviceHeartbeatChannelService _channel;
        private readonly ILogger<DeviceHeartbeatHostedService> _logger;

        private readonly ConcurrentDictionary<long, DeviceHeartbeatWorker> _workers = new();

        public DeviceHeartbeatHostedService(
            IServiceScopeFactory scopeFactory,
            DeviceHeartbeatChannelService channel,
            ILogger<DeviceHeartbeatHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _channel = channel;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation(
                "【设备心跳】已启动：独立通道 + 墙钟严格周期（在途跳拍，不阻塞采集）");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SyncWorkersAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "【设备心跳】同步配置异常");
                }

                try
                {
                    await Task.Delay(ConfigReloadInterval, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            foreach (var id in _workers.Keys.ToList())
                StopWorker(id);
        }

        private async Task SyncWorkersAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var devices = await db.DeviceConfigs.AsNoTracking()
                .Where(d => d.Enable && d.HeartbeatEnable && d.HeartbeatSignalConfigId != null && d.HeartbeatSignalConfigId > 0)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var active = new HashSet<long>();
            foreach (var device in devices)
            {
                var endpoint = await BuildEndpointAsync(db, device, ct).ConfigureAwait(false);
                if (endpoint == null)
                {
                    _logger.LogWarning(
                        "【设备心跳】信号无法解析，跳过 Device={Device} Signal=#{Signal}",
                        device.DeviceName, device.HeartbeatSignalConfigId);
                    continue;
                }

                active.Add(device.Id);

                if (_workers.TryGetValue(device.Id, out var existing))
                {
                    // 连接/信号变了：重建 worker；仅周期/值变了：热更新
                    if (!string.Equals(existing.Endpoint.ConnectionFingerprint, endpoint.ConnectionFingerprint, StringComparison.Ordinal))
                    {
                        StopWorker(device.Id);
                        StartWorker(endpoint);
                    }
                    else
                    {
                        existing.UpdateRuntime(endpoint);
                    }
                }
                else
                {
                    StartWorker(endpoint);
                }
            }

            foreach (var id in _workers.Keys.ToList())
            {
                if (!active.Contains(id))
                    StopWorker(id);
            }
        }

        private void StartWorker(HeartbeatEndpoint endpoint)
        {
            var cts = new CancellationTokenSource();
            var worker = new DeviceHeartbeatWorker(endpoint, _channel, _logger, cts);
            if (!_workers.TryAdd(endpoint.DeviceId, worker))
            {
                cts.Cancel();
                cts.Dispose();
                return;
            }

            worker.Start();
            _logger.LogInformation(
                "【设备心跳】启动 Device={Device} Interval={Interval}ms Mode={Mode} Channel=独立",
                endpoint.DeviceName, endpoint.IntervalMs, endpoint.Mode);
        }

        private void StopWorker(long deviceId)
        {
            if (!_workers.TryRemove(deviceId, out var worker))
                return;
            try
            {
                worker.Stop();
            }
            finally
            {
                _channel.Disconnect(worker.Endpoint.DeviceName);
            }

            _logger.LogInformation("【设备心跳】停止 Device={Device}", worker.Endpoint.DeviceName);
        }

        private static async Task<HeartbeatEndpoint?> BuildEndpointAsync(
            DeviceCollectionDbContext db,
            DeviceConfigDto device,
            CancellationToken ct)
        {
            var signalId = device.HeartbeatSignalConfigId!.Value;
            var intervalMs = device.HeartbeatIntervalMs > 0
                ? Math.Max(200, device.HeartbeatIntervalMs)
                : 1000;
            var mode = NormalizeMode(device.HeartbeatMode);
            var valueA = string.IsNullOrWhiteSpace(device.HeartbeatValue) ? "1" : device.HeartbeatValue.Trim();
            var valueB = string.IsNullOrWhiteSpace(device.HeartbeatValueAlt) ? "0" : device.HeartbeatValueAlt.Trim();

            var type = (device.DeviceType ?? "").Trim().ToUpperInvariant();
            var isSiemens = type.Contains("SIEMENS") || type == "S7";

            // 超时取周期的一半，上限 800ms，避免单次写拖太久；调度本身不等待写完成
            var writeTimeout = Math.Clamp(intervalMs / 2, 200, 800);

            if (!isSiemens)
            {
                var signal = await db.SignalFanucConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == signalId && s.DeviceConfigId == device.Id, ct)
                    .ConfigureAwait(false);
                if (signal == null) return null;

                return new HeartbeatEndpoint
                {
                    DeviceId = device.Id,
                    DeviceName = device.DeviceName,
                    DeviceType = device.DeviceType ?? "FANUC",
                    Ip = device.Ip,
                    Port = device.Port,
                    Rack = device.Rack,
                    Slot = device.Slot,
                    SignalConfigId = signalId,
                    AddressType = signal.AddressType ?? "",
                    Address = signal.Address,
                    DataType = signal.DataType ?? "",
                    ClientTag = $"hb:{signal.SignalName}",
                    IntervalMs = intervalMs,
                    Mode = mode,
                    ValueA = valueA,
                    ValueB = valueB,
                    WriteTimeoutMs = writeTimeout
                };
            }

            var s7 = await db.SignalSiemensConfigs.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == signalId && s.DeviceConfigId == device.Id, ct)
                .ConfigureAwait(false);
            if (s7 == null) return null;

            return new HeartbeatEndpoint
            {
                DeviceId = device.Id,
                DeviceName = device.DeviceName,
                DeviceType = device.DeviceType ?? "SIEMENS_S7",
                Ip = device.Ip,
                Port = device.Port,
                Rack = device.Rack,
                Slot = device.Slot,
                SignalConfigId = signalId,
                AddressType = s7.AddressType ?? "DB",
                Address = s7.StartByte,
                DbNumber = s7.DbNumber,
                StartByte = s7.StartByte,
                Bit = s7.Bit,
                DataType = s7.DataType ?? "Bool",
                AddressRaw = s7.AddressRaw,
                Length = s7.Length > 0 ? s7.Length : 1,
                ClientTag = $"hb:{s7.SignalName}",
                IntervalMs = intervalMs,
                Mode = mode,
                ValueA = valueA,
                ValueB = valueB,
                WriteTimeoutMs = writeTimeout
            };
        }

        private static string NormalizeMode(string? mode)
        {
            var m = (mode ?? "").Trim().ToLowerInvariant();
            return m is "fixed" or "toggle" ? m : "toggle";
        }

        /// <summary>单设备墙钟节拍器。</summary>
        private sealed class DeviceHeartbeatWorker
        {
            private readonly DeviceHeartbeatChannelService _channel;
            private readonly ILogger _logger;
            private readonly CancellationTokenSource _cts;
            private HeartbeatEndpoint _endpoint;
            private int _busy;
            private int _togglePhase;
            private DateTime _lastWarnUtc = DateTime.MinValue;
            private Task? _loop;

            public HeartbeatEndpoint Endpoint => _endpoint;

            public DeviceHeartbeatWorker(
                HeartbeatEndpoint endpoint,
                DeviceHeartbeatChannelService channel,
                ILogger logger,
                CancellationTokenSource cts)
            {
                _endpoint = endpoint;
                _channel = channel;
                _logger = logger;
                _cts = cts;
            }

            public void UpdateRuntime(HeartbeatEndpoint endpoint)
            {
                // 热更新周期/值/超时（连接指纹相同）
                Volatile.Write(ref _endpoint, endpoint);
            }

            public void Start()
            {
                _loop = Task.Run(() => RunAsync(_cts.Token));
            }

            public void Stop()
            {
                try { _cts.Cancel(); } catch { /* ignore */ }
                try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
                _cts.Dispose();
            }

            private async Task RunAsync(CancellationToken ct)
            {
                // 首拍尽快；之后严格按 IntervalMs 墙钟对齐
                var nextDue = DateTime.UtcNow;
                var connected = false;

                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        var ep = Volatile.Read(ref _endpoint);
                        var intervalMs = Math.Max(200, ep.IntervalMs);

                        var now = DateTime.UtcNow;
                        var delay = nextDue - now;
                        if (delay > TimeSpan.Zero)
                        {
                            // 分段等待，便于热更新周期尽快生效
                            var slice = delay.TotalMilliseconds > 50
                                ? TimeSpan.FromMilliseconds(50)
                                : delay;
                            await Task.Delay(slice, ct).ConfigureAwait(false);
                            continue;
                        }

                        // 到达或错过节拍：先排下一拍（墙钟），写走异步，调度永不被写阻塞
                        nextDue = nextDue.AddMilliseconds(intervalMs);
                        now = DateTime.UtcNow;
                        while (nextDue <= now)
                            nextDue = nextDue.AddMilliseconds(intervalMs);

                        if (!connected || !_channel.IsConnected(ep))
                        {
                            connected = await _channel.EnsureConnectedAsync(ep, ct).ConfigureAwait(false);
                            if (!connected)
                            {
                                WarnRare(ep, "心跳通道未连接，本拍跳过");
                                continue;
                            }
                        }

                        // 上一拍还在写：跳拍，不排队（保证周期不被拉长、不堵采集侧）
                        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                        {
                            WarnRare(ep, "上一拍心跳仍在途，本拍跳过（保持墙钟周期）");
                            continue;
                        }

                        var value = ResolveValue(ep);
                        _ = WriteBeatAsync(ep, value, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        var ep = Volatile.Read(ref _endpoint);
                        if ((DateTime.UtcNow - _lastWarnUtc).TotalSeconds >= 30)
                        {
                            _lastWarnUtc = DateTime.UtcNow;
                            _logger.LogWarning(ex, "【设备心跳】调度异常 Device={Device}", ep.DeviceName);
                        }
                        try { await Task.Delay(200, ct).ConfigureAwait(false); } catch { /* ignore */ }
                    }
                }
            }

            private async Task WriteBeatAsync(HeartbeatEndpoint ep, string value, CancellationToken ct)
            {
                try
                {
                    await _channel.WriteAsync(ep, value, ct).ConfigureAwait(false);
                    if (string.Equals(ep.Mode, "toggle", StringComparison.OrdinalIgnoreCase))
                        Interlocked.Increment(ref _togglePhase);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    WarnRare(ep, $"心跳写入超时 TimeoutMs={ep.WriteTimeoutMs}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if ((DateTime.UtcNow - _lastWarnUtc).TotalSeconds >= 30)
                    {
                        _lastWarnUtc = DateTime.UtcNow;
                        _logger.LogWarning(ex, "【设备心跳】写入失败 Device={Device}", ep.DeviceName);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            }

            private string ResolveValue(HeartbeatEndpoint ep)
            {
                if (!string.Equals(ep.Mode, "toggle", StringComparison.OrdinalIgnoreCase))
                    return ep.ValueA;
                // 偶数拍 A，奇数拍 B
                return (Volatile.Read(ref _togglePhase) & 1) == 0 ? ep.ValueA : ep.ValueB;
            }

            private void WarnRare(HeartbeatEndpoint ep, string message)
            {
                if ((DateTime.UtcNow - _lastWarnUtc).TotalSeconds < 30)
                    return;
                _lastWarnUtc = DateTime.UtcNow;
                _logger.LogWarning("【设备心跳】{Device}: {Message}", ep.DeviceName, message);
            }
        }
    }
}
