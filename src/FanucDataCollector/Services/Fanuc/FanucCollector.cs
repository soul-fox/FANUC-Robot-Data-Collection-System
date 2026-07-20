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
                        "设备 {Device} 初始连接失败，停止采集", fanucConfig.DeviceName);

                    deviceContext.Failure(ex, new Dictionary<string, object>
                    {
                        ["FailureReason"] = "InitialConnectionFailed"
                    });

                    return;
                }

                _logger.LogWarning("启动时连接失败，将进入自动重连流程 → {DeviceName}", fanucConfig.DeviceName);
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
            _healthMetrics.RecordConnectionStateChange(fanucConfig.DeviceName, connected);

            while (!stoppingToken.IsCancellationRequested)
            {
                // ==================== 检查熔断器 ====================
                if (_exceptionHandler.IsCircuitBreakerTripped(fanucConfig.DeviceName))
                {
                    _logger.LogWarning(LogEvents.CircuitBreakerTripped,
                        "设备 {DeviceName} 熔断器已触发，休眠 5 秒", fanucConfig.DeviceName);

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

                            _healthMetrics.RecordConnectionStateChange(fanucConfig.DeviceName, true);
                            _exceptionHandler.ResetFailures(fanucConfig.DeviceName, typeof(ConnectionLostException));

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

                            reconnectDelaySeconds = (int)action.WaitBeforeRetry.TotalSeconds;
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

                    foreach (var signal in fanucConfig.Signals)
                    {
                        if (!signal.EnableAlarm) continue;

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

                        try
                        {
                            switch (signal.AddressType?.ToUpper())
                            {
                                case "DI": value = await communication.ReadDIAsync(signal.Address); readSuccess = true; break;
                                case "DO": value = await communication.ReadDOAsync(signal.Address); readSuccess = true; break;
                                case "GI": value = await communication.ReadGIAsync(signal.Address); readSuccess = true; break;
                                case "GO": value = await communication.ReadGOAsync(signal.Address); readSuccess = true; break;
                                case "UI": value = await communication.ReadUIAsync(signal.Address); readSuccess = true; break;
                                case "UO": value = await communication.ReadUOAsync(signal.Address); readSuccess = true; break;
                                case "R": value = await communication.ReadRAsync(signal.Address); readSuccess = true; break;
                                case "PR_JOINT":
                                    var prJoint = await communication.ReadPR_JointAsync(signal.Address);
                                    value = string.Join(",", prJoint);
                                    readSuccess = true;
                                    break;
                                case "PR_WORLD":
                                    var prWorld = await communication.ReadPR_WorldAsync(signal.Address);
                                    value = string.Join(",", prWorld);
                                    readSuccess = true;
                                    break;
                                default: continue;
                            }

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

                    // ==================== 写入 InfluxDB（增强版） ====================
                    if (pointsToWrite.Any())
                    {
                        // ==================== 新增：先推送到前端 ====================
                        await PublishRealtimeDataAsync(
                            fanucConfig,
                            pointsToWrite,
                            stoppingToken);
                        // =======================================================


                        using var writeContext = _logContext.BeginNestedOperation(
                            "InfluxDBWrite",
                            fanucConfig.DeviceName,
                            cycleContext.OperationId,
                            new Dictionary<string, object>
                            {
                                ["PointCount"] = pointsToWrite.Count,
                                ["BatchSize"] = pointsToWrite.Count
                            });

                        var writeStopwatch = Stopwatch.StartNew();

                        try
                        {
                            _logger.LogDebug(LogEvents.WriteStart,
                                "开始写入 InfluxDB，数据点数: {PointCount}", pointsToWrite.Count);

                            await _timeSeriesWriter.WritePointsAsync(pointsToWrite, stoppingToken);

                            writeStopwatch.Stop();

                            writeContext.Success(new Dictionary<string, object>
                            {
                                ["PointsWritten"] = pointsToWrite.Count,
                                ["WriteMs"] = writeStopwatch.ElapsedMilliseconds,
                                ["ThroughputPointsPerSec"] = pointsToWrite.Count / (writeStopwatch.ElapsedMilliseconds / 1000.0)
                            });

                            _logger.LogInformation(LogEvents.WriteSuccess,
                                "批量写入 InfluxDB 成功 → 本次共 {Count} 条数据，耗时 {ElapsedMs}ms",
                                pointsToWrite.Count, writeStopwatch.ElapsedMilliseconds);

                            _healthMetrics.RecordCollectionCycle(
                                fanucConfig.DeviceName,
                                pointsToWrite.Count,
                                collectionStopwatch.Elapsed.TotalMilliseconds);

                            _healthMetrics.RecordWriteSuccess(
                                fanucConfig.DeviceName,
                                pointsToWrite.Count,
                                writeStopwatch.Elapsed.TotalMilliseconds);

                            _exceptionHandler.ResetFailures(fanucConfig.DeviceName, typeof(InfluxDbUnreachableException));
                            consecutiveWriteFailures = 0;

                            pointsWrittenThisPeriod += pointsToWrite.Count;
                        }
                        catch (Exception writeEx)
                        {
                            consecutiveWriteFailures++;

                            writeContext.Failure(writeEx, new Dictionary<string, object>
                            {
                                ["PointsLost"] = pointsToWrite.Count,
                                ["ConsecutiveFailures"] = consecutiveWriteFailures
                            });

                            _logger.LogError(LogEvents.WriteFailure, writeEx,
                                "写入 InfluxDB 失败（连续第 {Count} 次），丢失 {Points} 条数据",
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