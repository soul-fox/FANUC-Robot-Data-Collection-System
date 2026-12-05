using System.Collections.Concurrent;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.Siemens;

namespace FanucDataCollector.Services
{
    /// <summary>
    /// 设备采集运行时编排：支持按设备热启用 / 热禁用，无需重启服务。
    /// 采集 Task 异常退出后自动 Delay 重建；超过上限放弃并告警；巡检可补差集。
    /// </summary>
    public sealed class DeviceCollectionOrchestrator
    {
        /// <summary>异常退出后等待再拉起。</summary>
        private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);

        /// <summary>连续异常拉起超过该次数则放弃，需人工重新启用。</summary>
        private const int MaxRestartAttempts = 10;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly DeviceCollectorFactory _factory;
        private readonly FanucRobotManager _robotManager;
        private readonly SiemensPlcManager _siemensManager;
        private readonly HealthMetricsService _healthMetrics;
        private readonly ILogger<DeviceCollectionOrchestrator> _logger;

        private readonly ConcurrentDictionary<string, DeviceRuntime> _runtimes =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>连续异常重建次数（成功稳定跑或人工启停后清零）。</summary>
        private readonly ConcurrentDictionary<string, int> _restartAttempts =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>已放弃自动拉起的设备（超 MaxRestartAttempts）。</summary>
        private readonly ConcurrentDictionary<string, byte> _abandoned =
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

        public bool IsAbandoned(string deviceName)
            => !string.IsNullOrWhiteSpace(deviceName) && _abandoned.ContainsKey(deviceName);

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

        /// <summary>
        /// 巡检：配置中已启用但不在跑、且未放弃的设备 → 补启。
        /// </summary>
        public async Task ReconcileEnabledDevicesAsync(CancellationToken ct = default)
        {
            if (_appStopping.IsCancellationRequested)
                return;

            using var scope = _scopeFactory.CreateScope();
            var configService = scope.ServiceProvider.GetRequiredService<IDeviceConfigurationService>();
            var enabled = await configService.GetAllEnabledDevicesAsync().ConfigureAwait(false);

            foreach (var device in enabled)
            {
                ct.ThrowIfCancellationRequested();
                var name = device.DeviceName;
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                if (IsRunning(name))
                    continue;

                if (IsAbandoned(name))
                {
                    _logger.LogWarning(
                        "【采集巡检】设备 {Device} 已放弃自动拉起（连续异常超限），跳过；请在配置页重新启用",
                        name);
                    continue;
                }

                _logger.LogWarning(
                    "【采集巡检】已启用设备未在采集，补启 → {Device} ({Type})",
                    name, device.DeviceType);
                try
                {
                    await StartDeviceAsync(name, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "【采集巡检】补启失败 → {Device}", name);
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
                // 人工重新启用：清放弃标记与重试计数
                ClearRestartState(deviceName);

                if (_runtimes.ContainsKey(deviceName))
                {
                    _logger.LogInformation("设备 {Device} 配置变更，重启采集", deviceName);
                    await StopDeviceAsync(deviceName).ConfigureAwait(false);
                }

                await StartDeviceAsync(deviceName).ConfigureAwait(false);
            }
            else
            {
                ClearRestartState(deviceName);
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

            if (IsAbandoned(deviceName))
            {
                _logger.LogWarning(
                    "设备 {Device} 已因连续异常放弃自动拉起；请在配置页关闭再启用以重置",
                    deviceName);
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

            var startedName = configToUse.DeviceName;
            runtime.Task = Task.Run(async () =>
            {
                var unexpectedExit = false;
                try
                {
                    await collector.StartAsync(configToUse, linked.Token).ConfigureAwait(false);
                    // StartAsync 正常返回且非取消：视为异常退出（采集环不应自行结束）
                    if (!runtime.StopRequested && !_appStopping.IsCancellationRequested)
                    {
                        unexpectedExit = true;
                        _logger.LogError(
                            "设备 {Device} 采集循环意外返回（非取消），将尝试自动重建",
                            startedName);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (runtime.StopRequested || _appStopping.IsCancellationRequested)
                    {
                        _logger.LogInformation("设备 {Device} 采集已停止", startedName);
                    }
                    else
                    {
                        unexpectedExit = true;
                        _logger.LogError(
                            "设备 {Device} 采集任务被取消但非主动停止，将尝试自动重建",
                            startedName);
                    }
                }
                catch (Exception ex)
                {
                    unexpectedExit = true;
                    _logger.LogError(ex, "设备 {Device} 采集任务异常", startedName);
                    _healthMetrics.RecordException(startedName, ex);
                }
                finally
                {
                    _runtimes.TryRemove(startedName, out _);
                    try { linked.Dispose(); } catch { /* ignore */ }

                    if (unexpectedExit && !runtime.StopRequested && !_appStopping.IsCancellationRequested)
                        ScheduleAutoRestart(startedName);
                }
            }, CancellationToken.None);

            _logger.LogInformation("已热启动设备采集 → {Device} ({Type})",
                configToUse.DeviceName, configToUse.DeviceType);
        }

        public async Task StopDeviceAsync(string deviceName, TimeSpan? timeout = null)
        {
            if (!_runtimes.TryRemove(deviceName, out var runtime))
            {
                _robotManager.Disconnect(deviceName);
                _siemensManager.Disconnect(deviceName);
                _healthMetrics.RecordConnectionStateChange(deviceName, false);
                _logger.LogInformation("设备 {Device} 当前未在采集，已确保断开连接", deviceName);
                return;
            }

            runtime.StopRequested = true;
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

        private void ScheduleAutoRestart(string deviceName)
        {
            if (_appStopping.IsCancellationRequested || IsAbandoned(deviceName))
                return;

            var attempt = _restartAttempts.AddOrUpdate(deviceName, 1, (_, n) => n + 1);
            if (attempt > MaxRestartAttempts)
            {
                _abandoned[deviceName] = 1;
                _logger.LogError(
                    "【采集守护】设备 {Device} 连续异常退出 {Attempts} 次，已放弃自动拉起；UI 将显示未采集，请检查后在配置页重新启用",
                    deviceName, attempt);
                _healthMetrics.RecordException(
                    deviceName,
                    new InvalidOperationException(
                        $"采集任务连续异常退出 {attempt} 次，已放弃自动拉起"));
                return;
            }

            _logger.LogWarning(
                "【采集守护】设备 {Device} 将在 {Delay}s 后重建采集（第 {Attempt}/{Max} 次）",
                deviceName, RestartDelay.TotalSeconds, attempt, MaxRestartAttempts);

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(RestartDelay, _appStopping).ConfigureAwait(false);
                    if (_appStopping.IsCancellationRequested)
                        return;
                    if (IsRunning(deviceName) || IsAbandoned(deviceName))
                        return;

                    _logger.LogWarning("【采集守护】正在重建采集任务 → {Device} Attempt={Attempt}",
                        deviceName, attempt);
                    await StartDeviceAsync(deviceName).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_appStopping.IsCancellationRequested)
                {
                    // shutdown
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "【采集守护】重建采集失败 → {Device}", deviceName);
                }
            }, CancellationToken.None);
        }

        private void ClearRestartState(string deviceName)
        {
            _restartAttempts.TryRemove(deviceName, out _);
            _abandoned.TryRemove(deviceName, out _);
        }

        private sealed class DeviceRuntime
        {
            public string DeviceName { get; }
            public CancellationTokenSource Cts { get; }
            public Task Task { get; set; } = Task.CompletedTask;

            /// <summary>主动 Stop/禁用时置位，避免误触发自动重建。</summary>
            public volatile bool StopRequested;

            public DeviceRuntime(string deviceName, CancellationTokenSource cts)
            {
                DeviceName = deviceName;
                Cts = cts;
            }
        }
    }
}
