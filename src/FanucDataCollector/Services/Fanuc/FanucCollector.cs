using FanucDataCollector.Exceptions;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.TimeSeries;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using FanucDataCollector.Hubs;

namespace FanucDataCollector.Services.Fanuc
{
    public class FanucCollector : IDeviceCollector
    {
        private readonly ILogger<FanucCollector> _logger;
        private readonly FanucRobotManager _robotManager;
        private readonly ITimeSeriesWriter _timeSeriesWriter;
        private readonly IEventPublisher _eventPublisher;
        private readonly EventTriggerEngine _eventTriggerEngine;
        private readonly HealthMetricsService _healthMetrics;
        private readonly ExceptionHandlingService _exceptionHandler;
        private readonly LogContextService _logContext;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hubContext;
        private readonly AlarmService _alarmService;  // 新增

        public FanucCollector(
            ILogger<FanucCollector> logger,
            FanucRobotManager robotManager,
            ITimeSeriesWriter timeSeriesWriter,
            IEventPublisher eventPublisher,
            EventTriggerEngine eventTriggerEngine,
            HealthMetricsService healthMetrics,
            ExceptionHandlingService exceptionHandler,
            LogContextService logContext,
            IHubContext<DataCollectionHub, IDataCollectionClient> hubContext,
            AlarmService alarmService)  // 新增参数
        {
            _logger = logger;
            _robotManager = robotManager;
            _timeSeriesWriter = timeSeriesWriter;
            _eventPublisher = eventPublisher;
            _eventTriggerEngine = eventTriggerEngine;
            _healthMetrics = healthMetrics;
            _exceptionHandler = exceptionHandler;
            _logContext = logContext;
            _hubContext = hubContext;
            _alarmService = alarmService;  // 新增赋值
        }

        public async Task StartAsync(DeviceConfigDto config, CancellationToken stoppingToken)
        {
            // 尝试转换为 FanucConfig
            var fanucConfig = config as FanucConfig;

            if (fanucConfig == null)
            {
                _logger.LogError("配置类型错误，期望 FanucConfig");
                return;
            }

            // ==================== 创建设备级别的日志上下文 ====================
            using var deviceContext = _logContext.BeginOperation("DeviceCollection", fanucConfig.DeviceName, new Dictionary<string, object>
            {
                ["DeviceType"] = fanucConfig.DeviceType,
                ["DeviceIp"] = fanucConfig.Ip,
                ["PollingIntervalMs"] = fanucConfig.PollingIntervalMs,
                ["SignalCount"] = fanucConfig.Signals?.Count ?? 0
            });

            _logger.LogInformation(LogEvents.ServiceStarted,
                "启动 FANUC 采集器: {DeviceName}", config.DeviceName);

            // 启用/热启动时清掉历史熔断，避免旧状态阻断新采集任务
            _exceptionHandler.ClearDeviceState(fanucConfig.DeviceName);

            // ==================== 获取或创建机器人通信对象 ====================
            var communication = _robotManager.GetOrCreate(fanucConfig);

            // 启动时确保连接（封装在 Manager 里）
            bool connected = await _robotManager.EnsureConnectedAsync(fanucConfig);
            if (!connected)
            {
                var ex = new InitialConnectionFailedException(
                    fanucConfig.DeviceName,
                    fanucConfig.Ip,
                    fanucConfig.Port);

                var action = _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, "初始连接");

                if (action.Strategy == RecoveryStrategy.Stop)
                {
                    _logger.LogError(LogEvents.CriticalException,
                        "设备 {Device} 初始连接失败且熔断，将在 60 秒后进入重连循环（不退出采集任务）",
                        fanucConfig.DeviceName);

                    _healthMetrics.RecordConnectionStateChange(
                        fanucConfig.DeviceName, false, "FANUC", "InitialConnectionFailed");

                    await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
                    // 不 return：进入下方主循环做自动重连
                }
                else
                {
                    _logger.LogWarning("启动时连接失败，将进入自动重连流程 → {DeviceName}", fanucConfig.DeviceName);
                }
            }
            else
            {
                _exceptionHandler.ResetFailures(fanucConfig.DeviceName, typeof(InitialConnectionFailedException));

                _logger.LogInformation(LogEvents.ConnectionEstablished,
                    "设备 {DeviceName} 初始连接成功", fanucConfig.DeviceName);
            }

            // ==================== 注册 R 和 PR（根据 MySQL 配置动态注册） ====================
            if (connected)
            {
                bool registered = await communication.RegisterSignalsAsync(fanucConfig.Signals);
                if (registered)
                {
                    _logger.LogInformation(LogEvents.ConfigurationLoaded,
                        "R/PR 信号注册成功 → {DeviceName}，共 {Count} 个信号",
                        fanucConfig.DeviceName, fanucConfig.Signals?.Count ?? 0);
                }
                else
                {
                    _logger.LogWarning("R/PR 信号注册失败 → {DeviceName}", fanucConfig.DeviceName);
                }
            }

            _logger.LogInformation("FANUC 采集器已就绪，开始采集 → {DeviceName}", fanucConfig.DeviceName);

            // ==================== 重连策略相关 ====================
            DateTime lastReconnectAttempt = DateTime.MinValue;
            int reconnectDelaySeconds = 5;
            const int MaxReconnectDelaySeconds = 60;
            int reconnectAttemptCount = 0;

            // ==================== 周期性健康检查日志 ====================
            DateTime lastHealthLogTime = DateTime.MinValue;
            const int HealthLogIntervalSeconds = 30;
            int pointsWrittenThisPeriod = 0;

            // ==================== 异常跟踪变量 ====================
            int consecutiveWriteFailures = 0;
            DateTime lastConnectedTime = DateTime.UtcNow;

            // ==================== 记录初始连接状态 ====================
            _healthMetrics.RecordConnectionStateChange(
                fanucConfig.DeviceName, connected, "FANUC",
                connected ? "InitialConnection" : "InitialConnectionFailed");

            while (!stoppingToken.IsCancellationRequested)
            {
                // ==================== 检查熔断器 ====================
                // 熔断只暂停「已连接时的采集」，断线时仍允许重连（否则机器人修好后永远进不了重连）
                if (_exceptionHandler.IsCircuitBreakerTripped(fanucConfig.DeviceName)
                    && communication.IsConnected)
                {
                    _logger.LogWarning(LogEvents.CircuitBreakerTripped,
                        "设备 {DeviceName} 熔断器已触发，休眠 5 秒（连接正常，仅暂停采集）", fanucConfig.DeviceName);

                    await Task.Delay(5000, stoppingToken);
                    continue;
                }

                // ==================== 周期性健康检查日志 ====================
                if ((DateTime.Now - lastHealthLogTime).TotalSeconds >= HealthLogIntervalSeconds)
                {
                    string status = communication.IsConnected
                        ? "已连接"
                        : $"断开中（重连等待 {reconnectDelaySeconds}s）";

                    _logger.LogInformation(
                        "【健康检查】状态: {Status} | 本周期写入: {Count} 条 | 重连次数: {ReconnectCount}",
                        status, pointsWrittenThisPeriod, reconnectAttemptCount);

                    lastHealthLogTime = DateTime.Now;
                    pointsWrittenThisPeriod = 0;
                }

                // ==================== 自动重连逻辑（指数退避） ====================
                if (!communication.IsConnected)
                {
                    // 首次发现断线时推前端（RecordConnectionStateChange 内部去重）
                    _healthMetrics.RecordConnectionStateChange(
                        fanucConfig.DeviceName, false, "FANUC", "LinkLost");

                    TimeSpan timeSinceLastAttempt = DateTime.Now - lastReconnectAttempt;

                    if (timeSinceLastAttempt.TotalSeconds >= reconnectDelaySeconds)
                    {
                        _healthMetrics.RecordReconnectAttempt(fanucConfig.DeviceName);

                        reconnectAttemptCount++;

                        _logger.LogWarning(LogEvents.ReconnectAttempt,
                            "检测到机器人断开连接，第 {Attempt} 次尝试重连 → {DeviceName}",
                            reconnectAttemptCount, fanucConfig.DeviceName);

                        lastReconnectAttempt = DateTime.Now;

                        bool reconnected = await communication.ReconnectAsync();

                        if (reconnected)
                        {
                            _logger.LogInformation(LogEvents.ReconnectSuccess,
                                "机器人重连成功 → {DeviceName}（共尝试 {Attempt} 次）",
                                fanucConfig.DeviceName, reconnectAttemptCount);

                            _healthMetrics.RecordConnectionStateChange(
                                fanucConfig.DeviceName, true, "FANUC", "Reconnected");
                            _exceptionHandler.ClearDeviceState(fanucConfig.DeviceName);

                            lastConnectedTime = DateTime.UtcNow;
                            reconnectAttemptCount = 0;
                            reconnectDelaySeconds = 5;
                        }
                        else
                        {
                            var ex = new ConnectionLostException(
                                fanucConfig.DeviceName,
                                DateTime.UtcNow - lastConnectedTime);

                            var action = _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, "重连");

                            _logger.LogError(LogEvents.ReconnectFailed,
                                "机器人重连失败 → {DeviceName}，将在 {Delay} 秒后重试",
                                fanucConfig.DeviceName, (int)action.WaitBeforeRetry.TotalSeconds);

                            // 熔断 Stop 也只拉长等待，不退出采集任务
                            reconnectDelaySeconds = Math.Max(
                                (int)action.WaitBeforeRetry.TotalSeconds,
                                5);
                            reconnectDelaySeconds = Math.Min(reconnectDelaySeconds, MaxReconnectDelaySeconds);
                        }
                    }

                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                // ==================== 正常采集逻辑（增强版） ====================
                using var cycleContext = _logContext.BeginNestedOperation(
                    "CollectionCycle",
                    fanucConfig.DeviceName,
                    deviceContext.OperationId);

                var pointsToWrite = new List<TimeSeriesPoint>();
                var collectionStopwatch = Stopwatch.StartNew();
                var signalFailures = new Dictionary<string, int>();
                int successfulReads = 0;
                int failedReads = 0;

                try
                {
                    _logger.LogDebug(LogEvents.CollectionCycleStart,
                        "开始采集周期，信号数: {SignalCount}", fanucConfig.Signals?.Count ?? 0);

                    if (fanucConfig.Signals == null || !fanucConfig.Signals.Any())
                    {
                        await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
                        continue;
                    }

                    // 真机以太网下 DataTable.Refresh 极慢：整周期只 Refresh 一次，再按信号取值
                    var enabledSignals = fanucConfig.Signals.Where(s => s.EnableAlarm).ToList();
                    var snapRequests = enabledSignals
                        .Select(s => (s.AddressType, s.Address))
                        .ToList();
                    IReadOnlyDictionary<(string Type, int Address), object?> snapshot;
                    try
                    {
                        snapshot = await communication.ReadSnapshotAsync(snapRequests, stoppingToken);
                    }
                    catch (Exception snapEx)
                    {
                        _logger.LogError(snapEx, "设备 {DeviceName} 批量快照读取失败", fanucConfig.DeviceName);
                        communication.MarkDisconnected($"Snapshot exception: {snapEx.Message}");
                        snapshot = new Dictionary<(string, int), object?>();
                    }

                    // 快照过程中已标记断线：本周期不再假读，交给上方重连环
                    if (!communication.IsConnected)
                    {
                        collectionStopwatch.Stop();
                        _healthMetrics.RecordConnectionStateChange(
                            fanucConfig.DeviceName, false, "FANUC", "SnapshotDetectedDisconnect");
                        _logger.LogWarning(
                            "采集周期检测到断线，跳过本周期写入 → {DeviceName}", fanucConfig.DeviceName);
                        await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
                        continue;
                    }

                    foreach (var signal in enabledSignals)
                    {
                        // ==================== 为每个信号创建上下文 ====================
                        using var signalContext = _logContext.BeginNestedOperation(
                            "SignalRead",
                            fanucConfig.DeviceName,
                            cycleContext.OperationId,
                            new Dictionary<string, object>
                            {
                                ["SignalName"] = signal.SignalName,
                                ["AddressType"] = signal.AddressType,
                                ["Address"] = signal.Address
                            });

                        object? value = null;
                        bool isAlarm = false;
                        bool readSuccess = false;
                        var typeKey = (signal.AddressType ?? string.Empty).Trim().ToUpperInvariant();
                        var snapKey = (typeKey, signal.Address);

                        try
                        {
                            if (!snapshot.TryGetValue(snapKey, out value) || value is null)
                            {
                                // 快照未取到值：按失败处理，禁止再单点 Refresh（否则真机又会拖慢整周期）
                                throw new InvalidOperationException(
                                    $"快照未包含有效值: {signal.AddressType}[{signal.Address}]");
                            }

                            if (value is double[] prArr)
                                value = string.Join(",", prArr);

                            readSuccess = true;

                            if (readSuccess)
                            {
                                signalContext.Success(new Dictionary<string, object>
                                {
                                    ["Value"] = value?.ToString() ?? "null",
                                    ["ReadTimeMs"] = signalContext.ElapsedMilliseconds
                                });

                                _logger.LogTrace(LogEvents.SignalReadSuccess,
                                    "信号读取成功: {SignalName} = {Value}", signal.SignalName, value);

                                _exceptionHandler.ResetFailures(fanucConfig.DeviceName, typeof(SignalReadFailedException));
                                successfulReads++;
                            }
                        }
                        catch (Exception readEx)
                        {
                            var signalKey = $"{signal.AddressType}[{signal.Address}]";
                            var failCount = signalFailures.GetValueOrDefault(signalKey, 0) + 1;
                            signalFailures[signalKey] = failCount;

                            signalContext.Failure(readEx, new Dictionary<string, object>
                            {
                                ["FailureCount"] = failCount
                            });

                            _logger.LogWarning(LogEvents.SignalReadFailure, readEx,
                                "信号读取失败: {SignalName} ({AddressType}[{Address}])，连续失败 {Count} 次",
                                signal.SignalName, signal.AddressType, signal.Address, failCount);

                            var ex = new SignalReadFailedException(
                                fanucConfig.DeviceName,
                                signal.SignalName,
                                signal.AddressType,
                                signal.Address,
                                failCount);

                            var action = _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, $"读取 {signal.SignalName}");

                            failedReads++;

                            if (action.Strategy == RecoveryStrategy.Degrade)
                            {
                                continue;
                            }
                            else if (action.Strategy == RecoveryStrategy.Ignore)
                            {
                                value = GetDefaultValue(signal.AddressType);
                            }
                            else
                            {
                                continue;
                            }
                        }

                        // ==================== 数据校验 ====================
                        double numericValue = 0.0;
                        bool isNumeric = false;

                        if (value is IConvertible convertible &&
                            signal.AddressType?.ToUpper() != "PR_JOINT" &&
                            signal.AddressType?.ToUpper() != "PR_WORLD")
                        {
                            numericValue = convertible.ToDouble(null);
                            isNumeric = true;

                            if (signal.MinValue.HasValue && numericValue < signal.MinValue.Value)
                            {
                                var ex = new DataValidationException(
                                    fanucConfig.DeviceName,
                                    signal.SignalName,
                                    numericValue,
                                    $"< {signal.MinValue.Value}");

                                _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, "数据校验");

                                _logger.LogWarning(LogEvents.DataValidationFailed,
                                    "数据校验失败: {SignalName} = {Value} < {MinValue}",
                                    signal.SignalName, numericValue, signal.MinValue.Value);

                                isAlarm = true;
                            }
                            else if (signal.MaxValue.HasValue && numericValue > signal.MaxValue.Value)
                            {
                                var ex = new DataValidationException(
                                    fanucConfig.DeviceName,
                                    signal.SignalName,
                                    numericValue,
                                    $"> {signal.MaxValue.Value}");

                                _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, "数据校验");

                                _logger.LogWarning(LogEvents.DataValidationFailed,
                                    "数据校验失败: {SignalName} = {Value} > {MaxValue}",
                                    signal.SignalName, numericValue, signal.MaxValue.Value);

                                isAlarm = true;
                            }
                        }

                        // ==================== 动态阈值报警判断（RecordingWindow 锁存阈值） ====================
                        if (isNumeric)
                        {
                            var alarmWindows = _eventTriggerEngine.GetActiveRecordingWindows(fanucConfig.DeviceName);

                            foreach (var window in alarmWindows)
                            {
                                if (!window.LatchedThresholds.TryGetValue(signal.Id, out double latchedThreshold))
                                    continue;

                                if (!window.AlarmConfigurations.TryGetValue(signal.Id, out var alarmConfig))
                                    continue;

                                double? latchedHighThreshold = window.LatchedHighThresholds.TryGetValue(signal.Id, out var high)
                                    ? high
                                    : null;

                                bool conditionMet = EvaluateAlarmCondition(
                                    currentValue: numericValue,
                                    threshold: latchedThreshold,
                                    highThreshold: latchedHighThreshold,
                                    condition: alarmConfig.Condition,
                                    thresholdOffset: alarmConfig.ThresholdOffset);

                                if (conditionMet)
                                {
                                    isAlarm = true;

                                    // 边沿去重：仅从正常→报警时落库/推送，避免每个采集周期刷库
                                    if (window.ActiveAlarmSignals.TryAdd(signal.Id, 0))
                                    {
                                        _logger.LogWarning(
                                            "【报警触发】Device={Device}, Signal={Signal}, Value={Value:F2}, Threshold={Threshold:F2}, Condition={Condition}",
                                            fanucConfig.DeviceName, signal.SignalName, numericValue, latchedThreshold, alarmConfig.Condition);

                                        var windowCapture = window;
                                        var signalCapture = signal;
                                        var valueCapture = numericValue;
                                        var thresholdCapture = latchedThreshold;
                                        var configCapture = alarmConfig;

                                        _ = Task.Run(async () =>
                                        {
                                            try
                                            {
                                                await _alarmService.RecordAlarmSnapshotAsync(
                                                    windowCapture, signalCapture, valueCapture, thresholdCapture, configCapture);
                                            }
                                            catch (Exception ex)
                                            {
                                                _logger.LogError(ex, "记录报警快照失败");
                                            }
                                        });
                                    }

                                    break;
                                }

                                // 条件恢复：允许下次再次边沿触发
                                window.ActiveAlarmSignals.TryRemove(signal.Id, out _);
                            }

                            // 始终监控的布尔报警（未绑定记录窗口）
                            if (_eventTriggerEngine.TryGetContinuousBoolAlarm(
                                    fanucConfig.DeviceName, signal.Id, out var boolAlarm) &&
                                boolAlarm != null)
                            {
                                var boolMet = EvaluateAlarmCondition(
                                    numericValue,
                                    threshold: string.Equals(boolAlarm.Condition, "BoolFalse", StringComparison.OrdinalIgnoreCase) ? 0 : 1,
                                    highThreshold: null,
                                    condition: boolAlarm.Condition,
                                    thresholdOffset: 0);
                                if (boolMet)
                                {
                                    isAlarm = true;
                                    if (_eventTriggerEngine.TryBeginContinuousBoolAlarm(fanucConfig.DeviceName, signal.Id))
                                    {
                                        var signalCapture = signal;
                                        var valueCapture = numericValue;
                                        var configCapture = boolAlarm;
                                        var deviceCapture = fanucConfig.DeviceName;
                                        _ = Task.Run(async () =>
                                        {
                                            try
                                            {
                                                await _alarmService.RecordContinuousAlarmAsync(
                                                    deviceCapture,
                                                    fanucConfig.DeviceType ?? "FANUC",
                                                    signalCapture.Id,
                                                    signalCapture.SignalName,
                                                    valueCapture,
                                                    configCapture);
                                            }
                                            catch (Exception ex)
                                            {
                                                _logger.LogError(ex, "记录布尔报警失败");
                                            }
                                        });
                                    }
                                }
                                else
                                {
                                    _eventTriggerEngine.EndContinuousBoolAlarm(fanucConfig.DeviceName, signal.Id);
                                }
                            }
                        }
                        // ==================================================================================

                        // ==================== 构建 InfluxDB 写入值 ====================
                        string fieldName;
                        object fieldValue;

                        if (signal.AddressType?.ToUpper() is "PR_JOINT" or "PR_WORLD")
                        {
                            fieldName = "value_str";
                            fieldValue = value?.ToString() ?? "";
                        }
                        else if (value is bool b)
                        {
                            fieldName = "value";
                            fieldValue = b ? 1.0 : 0.0;
                        }
                        else
                        {
                            fieldName = "value";
                            try
                            {
                                fieldValue = Convert.ToDouble(value ?? 0);
                            }
                            catch
                            {
                                fieldValue = 0.0;
                            }
                        }

                        // ==================== 构建 TimeSeriesPoint ====================
                        var point = new TimeSeriesPoint
                        {
                            Measurement = "robot_signal",
                            Tags = new Dictionary<string, string>
                            {
                                ["device_name"] = fanucConfig.DeviceName,
                                ["signal_name"] = signal.SignalName,
                                ["address_type"] = signal.AddressType,
                                ["address"] = signal.Address.ToString(),
                                ["is_alarm"] = isAlarm.ToString().ToLower()
                            },
                            Fields = new Dictionary<string, object> { [fieldName] = fieldValue },
                            Timestamp = DateTime.UtcNow
                        };

                        // ==================== 附加 session_id ====================
                        var activeSession = _eventTriggerEngine.GetActiveSession(fanucConfig.DeviceName);
                        if (activeSession != null)
                        {
                            point.Tags["session_id"] = activeSession.SessionId;
                        }

                        // ==================== 附加 snapshot_id ====================
                        var activeWindows = _eventTriggerEngine.GetActiveRecordingWindows(fanucConfig.DeviceName);
                        if (activeWindows.Any())
                        {
                            foreach (var win in activeWindows)
                            {
                                if (win.RecordSignalConfigIds == null || !win.RecordSignalConfigIds.Any())
                                    continue;

                                if (win.RecordSignalConfigIds.Contains(signal.Id))
                                {
                                    point.Tags["snapshot_id"] = win.SnapshotId.ToString();
                                    break;
                                }
                            }
                        }

                        // ==================== 发布信号变化事件 ====================
                        var signalEvent = new SignalChangedEvent
                        {
                            DeviceName = fanucConfig.DeviceName,
                            SignalName = signal.SignalName,
                            AddressType = signal.AddressType,
                            Address = signal.Address,
                            Value = value,
                            Timestamp = DateTime.UtcNow
                        };
                        await _eventPublisher.PublishAsync(signalEvent, stoppingToken);

                        pointsToWrite.Add(point);
                    }

                    collectionStopwatch.Stop();

                    // 采集耗时与 Influx 解耦：读完即记账，不依赖写库是否成功
                    _healthMetrics.RecordCollectionCycle(
                        fanucConfig.DeviceName,
                        pointsToWrite.Count,
                        collectionStopwatch.Elapsed.TotalMilliseconds);

                    // ==================== 写入 InfluxDB（异步入队，不阻塞下一轮采集） ====================
                    if (pointsToWrite.Any())
                    {
                        await PublishRealtimeDataAsync(
                            fanucConfig,
                            pointsToWrite,
                            stoppingToken);

                        try
                        {
                            _logger.LogDebug(LogEvents.WriteStart,
                                "入队写入 InfluxDB，数据点数: {PointCount}", pointsToWrite.Count);

                            await _timeSeriesWriter.WritePointsAsync(pointsToWrite, stoppingToken);

                            // 入队成功即计入本周期提交量；真正写成功由 QueuedTimeSeriesWriter 记健康指标
                            pointsWrittenThisPeriod += pointsToWrite.Count;
                            consecutiveWriteFailures = 0;
                            _exceptionHandler.ResetFailures(fanucConfig.DeviceName, typeof(InfluxDbUnreachableException));
                        }
                        catch (Exception writeEx)
                        {
                            consecutiveWriteFailures++;

                            _logger.LogError(LogEvents.WriteFailure, writeEx,
                                "InfluxDB 写入入队失败（连续第 {Count} 次），丢失 {Points} 条数据",
                                consecutiveWriteFailures, pointsToWrite.Count);

                            var ex = new InfluxDbUnreachableException(
                                "http://localhost:8899",
                                pointsToWrite.Count,
                                consecutiveWriteFailures);

                            var action = _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, "写入 InfluxDB");

                            _healthMetrics.RecordWriteFailure(fanucConfig.DeviceName, pointsToWrite.Count);

                            if (action.Strategy == RecoveryStrategy.Degrade)
                            {
                                await Task.Delay((int)(fanucConfig.PollingIntervalMs * 1.5), stoppingToken);
                            }
                        }
                    }

                    // ==================== 采集周期完成 ====================
                    cycleContext.Success(new Dictionary<string, object>
                    {
                        ["CollectionMs"] = collectionStopwatch.ElapsedMilliseconds,
                        ["SignalsCollected"] = pointsToWrite.Count,
                        ["SuccessfulReads"] = successfulReads,
                        ["FailedReads"] = failedReads,
                        ["ReadSuccessRate"] = successfulReads + failedReads > 0
                            ? (double)successfulReads / (successfulReads + failedReads) * 100
                            : 100
                    });

                    _logger.LogDebug(LogEvents.CollectionCycleComplete,
                        "采集周期完成，耗时 {ElapsedMs}ms，采集 {Count} 个信号（成功: {Success}, 失败: {Failed}）",
                        collectionStopwatch.ElapsedMilliseconds, pointsToWrite.Count, successfulReads, failedReads);
                }
                catch (Exception ex)
                {
                    cycleContext.Failure(ex, new Dictionary<string, object>
                    {
                        ["SignalsProcessed"] = pointsToWrite.Count,
                        ["ElapsedMs"] = collectionStopwatch.ElapsedMilliseconds
                    });

                    _exceptionHandler.HandleException(ex, fanucConfig.DeviceName, "采集循环");
                    _healthMetrics.RecordException(fanucConfig.DeviceName, ex);

                    if (pointsToWrite.Any())
                    {
                        _healthMetrics.RecordWriteFailure(fanucConfig.DeviceName, pointsToWrite.Count);
                    }

                    _logger.LogError(LogEvents.CriticalException, ex,
                        "采集过程中发生异常: {DeviceName}", fanucConfig.DeviceName);
                }

                await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
            }

            // ==================== 设备采集结束 ====================
            deviceContext.Success(new Dictionary<string, object>
            {
                ["FinalStatus"] = "Stopped",
                ["TotalRunTimeMs"] = deviceContext.ElapsedMilliseconds
            });

            _logger.LogInformation(LogEvents.ServiceStopped,
                "FANUC 采集器已停止: {DeviceName}，总运行时间: {Duration}ms",
                fanucConfig.DeviceName, deviceContext.ElapsedMilliseconds);
        }

        // ==================== 辅助方法 ====================

        /// <summary>
        /// 评估报警条件是否满足
        /// </summary>
        private bool EvaluateAlarmCondition(
            double currentValue,
            double threshold,
            double? highThreshold,
            string condition,
            double thresholdOffset)
        {
            return condition switch
            {
                "GreaterThan" => currentValue > threshold,
                "LessThan" => currentValue < threshold,
                "Equals" => Math.Abs(currentValue - threshold) < 0.001,
                "NotEquals" => Math.Abs(currentValue - threshold) >= 0.001,
                "GreaterThanOrEqual" => currentValue >= threshold,
                "LessThanOrEqual" => currentValue <= threshold,
                "OutsideRange" => EvaluateOutsideRange(currentValue, threshold, highThreshold, thresholdOffset),
                "BoolTrue" => currentValue >= 0.5,
                "BoolFalse" => currentValue < 0.5,
                _ => false
            };
        }

        /// <summary>
        /// OutsideRange：优先使用已锁存上下限；否则用 threshold ± |offset|
        /// </summary>
        private static bool EvaluateOutsideRange(
            double currentValue,
            double lowThreshold,
            double? highThreshold,
            double thresholdOffset)
        {
            double low = lowThreshold;
            double high;

            if (highThreshold.HasValue)
            {
                high = highThreshold.Value;
            }
            else if (Math.Abs(thresholdOffset) > double.Epsilon)
            {
                var half = Math.Abs(thresholdOffset);
                low = lowThreshold - half;
                high = lowThreshold + half;
            }
            else
            {
                return false;
            }

            if (high < low)
                (low, high) = (high, low);

            if (Math.Abs(high - low) < double.Epsilon)
                return false;

            return currentValue < low || currentValue > high;
        }

        private object GetDefaultValue(string? addressType)
        {
            return addressType?.ToUpper() switch
            {
                "DI" or "DO" or "UI" or "UO" => false,
                "GI" or "GO" => 0,
                "R" => 0.0,
                "PR_JOINT" or "PR_WORLD" => "0,0,0,0,0,0",
                _ => 0
            };
        }


        // ==================== SignalR 实时推送 ====================

        /// <summary>
        /// 将一个采集周期的数据批量推送给前端
        /// SignalR 推送失败不能中断设备采集
        /// </summary>
        private async Task PublishRealtimeDataAsync(
            FanucConfig config,
            IReadOnlyCollection<TimeSeriesPoint> points,
            CancellationToken cancellationToken)
        {
            if (points.Count == 0) return;

            try
            {
                var payload = new RealtimeSignalBatchDto
                {
                    DeviceName = config.DeviceName,
                    DeviceType = config.DeviceType,
                    Timestamp = DateTime.UtcNow,
                    Signals = points.Select(point =>
                    {
                        int.TryParse(
                            point.Tags.GetValueOrDefault("address"),
                            out var address);

                        object? value = null;

                        if (point.Fields.TryGetValue("value", out var numericValue))
                        {
                            value = numericValue;
                        }
                        else if (point.Fields.TryGetValue("value_str", out var stringValue))
                        {
                            value = stringValue;
                        }

                        return new RealtimeSignalValueDto
                        {
                            SignalName = point.Tags.GetValueOrDefault("signal_name") ?? "",
                            AddressType = point.Tags.GetValueOrDefault("address_type") ?? "",
                            Address = address,
                            AddressRaw = null,  // FANUC 暂不使用复杂地址
                            Value = value,
                            IsAlarm = string.Equals(
                                point.Tags.GetValueOrDefault("is_alarm"),
                                "true",
                                StringComparison.OrdinalIgnoreCase),
                            SessionId = point.Tags.GetValueOrDefault("session_id"),
                            SnapshotId = point.Tags.GetValueOrDefault("snapshot_id"),
                            SignalTimestamp = null  // 可选：如果需要精确信号时间，可从 point.Timestamp 获取
                        };
                    }).ToList()
                };

                var groupName = DataCollectionHub.GetDeviceGroupName(config.DeviceName);

                await _hubContext.Clients.Group(groupName).ReceiveSignalData(payload);
                // 临时：向所有前端广播（不使用设备分组）
                //await _hubContext.Clients.All.ReceiveSignalData(payload);

                _logger.LogTrace(
                    "[SignalR] 推送实时数据成功，Device={Device}, SignalCount={Count}",
                    config.DeviceName,
                    payload.Signals.Count);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 服务停止时不作为异常处理
            }
            catch (Exception ex)
            {
                // SignalR 失败不应中断机器人采集和 InfluxDB 写入
                _logger.LogWarning(
                    ex,
                    "[SignalR] 推送实时数据失败，Device={Device}, PointCount={Count}",
                    config.DeviceName,
                    points.Count);
            }
        }
    }
}