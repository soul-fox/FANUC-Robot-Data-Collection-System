using System.Collections.Concurrent;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.Siemens;

namespace FanucDataCollector.Services
{
    /// <summary>
    /// 设备采集运行时编排：支持按设备热启用 / 热禁用，无需重启服务。
    /// </summary>
    public sealed class DeviceCollectionOrchestrator
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly DeviceCollectorFactory _factory;
        private readonly FanucRobotManager _robotManager;
        private readonly SiemensPlcManager _siemensManager;
        private readonly HealthMetricsService _healthMetrics;
        private readonly ILogger<DeviceCollectionOrchestrator> _logger;

        private readonly ConcurrentDictionary<string, DeviceRuntime> _runtimes =
            new(StringComparer.OrdinalIgnoreCase);

        private CancellationToken _appStopping = CancellationToken.None;
        private readonly object _gate = new();

        public DeviceCollectionOrchestrator(
            IServiceScopeFactory scopeFactory,
            DeviceCollectorFactory factory,
            FanucRobotManager robotManager,
            SiemensPlcManager siemensManager,
            HealthMetricsService healthMetrics,
            ILogger<DeviceCollectionOrchestrator> logger)
        {
            _scopeFactory = scopeFactory;
            _factory = factory;
            _robotManager = robotManager;
            _siemensManager = siemensManager;
            _healthMetrics = healthMetrics;
            _logger = logger;
        }

        public void BindAppStopping(CancellationToken appStopping)
        {
            _appStopping = appStopping;
        }

        public IReadOnlyCollection<string> GetRunningDeviceNames()
            => _runtimes.Keys.ToList();

        public bool IsRunning(string deviceName)
            => _runtimes.ContainsKey(deviceName);

        /// <summary>启动所有数据库中已启用的设备。</summary>
        public async Task StartAllEnabledAsync(CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var configService = scope.ServiceProvider.GetRequiredService<IDeviceConfigurationService>();
            var enabled = await configService.GetAllEnabledDevicesAsync();

            _logger.LogInformation("准备启动已启用设备，共 {Count} 台", enabled.Count);

            foreach (var device in enabled)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await StartDeviceAsync(device.DeviceName, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "启动设备失败: {Device}", device.DeviceName);
                }
            }
        }

        /// <summary>停止全部运行中的采集（服务关闭时）。</summary>
        public async Task StopAllAsync(TimeSpan? timeout = null)
        {
            var names = _runtimes.Keys.ToList();
            foreach (var name in names)
            {
                try
                {
                    await StopDeviceAsync(name, timeout).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "停止设备采集时异常: {Device}", name);
                }
            }
        }

        /// <summary>
        /// 配置变更后应用：启用则启动/重启；禁用则停止并断开。
        /// </summary>
        public async Task ApplyDeviceEnableStateAsync(string deviceName, bool enable)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return;

            if (enable)
            {
                // 已在跑：先停再启，确保 IP/周期等配置生效
                if (_runtimes.ContainsKey(deviceName))
                {
                    _logger.LogInformation("设备 {Device} 配置变更，重启采集", deviceName);
                    await StopDeviceAsync(deviceName).ConfigureAwait(false);
                }

                await StartDeviceAsync(deviceName).ConfigureAwait(false);
            }
            else
            {
                await StopDeviceAsync(deviceName).ConfigureAwait(false);
            }
        }

        public async Task StartDeviceAsync(string deviceName, CancellationToken ct = default)
        {
            if (_appStopping.IsCancellationRequested)
            {
                _logger.LogWarning("应用正在停止，忽略启动设备 {Device}", deviceName);
                return;
            }

            lock (_gate)
            {
                if (_runtimes.ContainsKey(deviceName))
                {
                    _logger.LogInformation("设备 {Device} 已在采集中，跳过重复启动", deviceName);
                    return;
                }
            }

            using var scope = _scopeFactory.CreateScope();
            var configService = scope.ServiceProvider.GetRequiredService<IDeviceConfigurationService>();

            var devices = await configService.GetAllEnabledDevicesAsync().ConfigureAwait(false);
            var device = devices.FirstOrDefault(d =>
                string.Equals(d.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));

            if (device == null)
            {
                // 可能未启用：再查是否存在但 Enable=false
                _logger.LogWarning("设备 {Device} 未启用或不存在，无法启动采集", deviceName);
                return;
            }

            DeviceConfigDto? configToUse = null;
            var type = (device.DeviceType ?? string.Empty).Trim().ToUpperInvariant();
            if (type is "FANUC" or "")
            {
                configToUse = await configService.GetFanucConfigAsync(device.DeviceName).ConfigureAwait(false);
            }
            else if (type == "SIEMENS_S7")
            {
                configToUse = await configService.GetSiemensConfigAsync(device.DeviceName).ConfigureAwait(false);
            }

            if (configToUse == null)
            {
                _logger.LogWarning("未找到可用采集配置: {Type} - {Device}", device.DeviceType, device.DeviceName);
                return;
            }

            IDeviceCollector collector;
            try
            {
                collector = _factory.Create(configToUse.DeviceType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建设备采集器失败: {Type} - {Device}",
                    configToUse.DeviceType, configToUse.DeviceName);
                return;
            }

            var linked = CancellationTokenSource.CreateLinkedTokenSource(_appStopping, ct);
            var runtime = new DeviceRuntime(configToUse.DeviceName, linked);

            if (!_runtimes.TryAdd(configToUse.DeviceName, runtime))
            {
                linked.Dispose();
                _logger.LogWarning("设备 {Device} 启动竞争失败，已有运行实例", configToUse.DeviceName);
                return;
            }

            runtime.Task = Task.Run(async () =>
            {
                try
                {
                    await collector.StartAsync(configToUse, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("设备 {Device} 采集已停止", configToUse.DeviceName);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "设备 {Device} 采集任务异常", configToUse.DeviceName);
                    _healthMetrics.RecordException(configToUse.DeviceName, ex);
                }
                finally
                {
                    _runtimes.TryRemove(configToUse.DeviceName, out _);
                    linked.Dispose();
                }
            }, CancellationToken.None);

            _logger.LogInformation("已热启动设备采集 → {Device} ({Type})",
                configToUse.DeviceName, configToUse.DeviceType);
        }

        public async Task StopDeviceAsync(string deviceName, TimeSpan? timeout = null)
        {
            if (!_runtimes.TryRemove(deviceName, out var runtime))
            {
                // 即使未在跑，也确保断开连接（禁用设备时）
                _robotManager.Disconnect(deviceName);
                _siemensManager.Disconnect(deviceName);
                _healthMetrics.RecordConnectionStateChange(deviceName, false);
                _logger.LogInformation("设备 {Device} 当前未在采集，已确保断开连接", deviceName);
                return;
            }

            _logger.LogInformation("正在停止设备采集 → {Device}", deviceName);
            try
            {
                runtime.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // ignore
            }

            var wait = timeout ?? TimeSpan.FromSeconds(8);
            try
            {
                var completed = await Task.WhenAny(runtime.Task, Task.Delay(wait)).ConfigureAwait(false);
                if (completed != runtime.Task)
                    _logger.LogWarning("设备 {Device} 采集未在 {Sec}s 内退出，继续断开连接", deviceName, wait.TotalSeconds);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "等待设备 {Device} 停止时异常", deviceName);
            }

            _robotManager.Disconnect(deviceName);
            _siemensManager.Disconnect(deviceName);
            _healthMetrics.RecordConnectionStateChange(deviceName, false);
            _logger.LogInformation("设备采集已停止并断开 → {Device}", deviceName);
        }

        private sealed class DeviceRuntime
        {
            public string DeviceName { get; }
            public CancellationTokenSource Cts { get; }
            public Task Task { get; set; } = Task.CompletedTask;

            public DeviceRuntime(string deviceName, CancellationTokenSource cts)
            {
                DeviceName = deviceName;
                Cts = cts;
            }
        }
    }
}
