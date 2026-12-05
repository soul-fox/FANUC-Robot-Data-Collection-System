using System.Diagnostics;
using FanucDataCollector.Exceptions;
using FanucDataCollector.Hubs;
using FanucDataCollector.Options;
using FanucDataCollector.Options.Siemens;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.TimeSeries;
using Microsoft.AspNetCore.SignalR;

namespace FanucDataCollector.Services.Siemens
{
    /// <summary>西门子 S7 采集器（DB/I/Q/M · Bool/Byte/Int/UInt/DInt/UDInt/Real/LReal/String/WString）。</summary>
    public class SiemensCollector : IDeviceCollector
    {
        private readonly ILogger<SiemensCollector> _logger;
        private readonly SiemensPlcManager _plcManager;
        private readonly ITimeSeriesWriter _timeSeriesWriter;
        private readonly IEventPublisher _eventPublisher;
        private readonly EventTriggerEngine _eventTriggerEngine;
        private readonly HealthMetricsService _healthMetrics;
        private readonly ExceptionHandlingService _exceptionHandler;
        private readonly LogContextService _logContext;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hubContext;
        private readonly AlarmService _alarmService;

        public SiemensCollector(
            ILogger<SiemensCollector> logger,
            SiemensPlcManager plcManager,
            ITimeSeriesWriter timeSeriesWriter,
            IEventPublisher eventPublisher,
            EventTriggerEngine eventTriggerEngine,
            HealthMetricsService healthMetrics,
            ExceptionHandlingService exceptionHandler,
            LogContextService logContext,
            IHubContext<DataCollectionHub, IDataCollectionClient> hubContext,
            AlarmService alarmService)
        {
            _logger = logger;
            _plcManager = plcManager;
            _timeSeriesWriter = timeSeriesWriter;
            _eventPublisher = eventPublisher;
            _eventTriggerEngine = eventTriggerEngine;
            _healthMetrics = healthMetrics;
            _exceptionHandler = exceptionHandler;
            _logContext = logContext;
            _hubContext = hubContext;
            _alarmService = alarmService;
        }

        public async Task StartAsync(DeviceConfigDto config, CancellationToken stoppingToken)
        {
            if (config is not SiemensConfig s7Config)
            {
                _logger.LogError("配置类型错误，期望 SiemensConfig");
                return;
            }

            using var deviceContext = _logContext.BeginOperation("DeviceCollection", s7Config.DeviceName, new Dictionary<string, object>
            {
                ["DeviceType"] = s7Config.DeviceType,
                ["DeviceIp"] = s7Config.Ip,
                ["PollingIntervalMs"] = s7Config.PollingIntervalMs,
                ["SignalCount"] = s7Config.Signals?.Count ?? 0
            });

            _logger.LogInformation(LogEvents.ServiceStarted,
                "启动西门子采集器: {DeviceName}", s7Config.DeviceName);

            var communication = _plcManager.GetOrCreate(s7Config);
            bool connected = await _plcManager.EnsureConnectedAsync(s7Config);
            if (!connected)
            {
                var ex = new InitialConnectionFailedException(
                    s7Config.DeviceName, s7Config.Ip, s7Config.Port);
                var action = _exceptionHandler.HandleException(ex, s7Config.DeviceName, "初始连接");
                if (action.Strategy == RecoveryStrategy.Stop)
                {
                    deviceContext.Failure(ex, new Dictionary<string, object>
                    {
                        ["FailureReason"] = "InitialConnectionFailed"
                    });
                    return;
                }
                _logger.LogWarning("启动时连接失败，将进入自动重连 → {Device}", s7Config.DeviceName);
            }
            else
            {
                _exceptionHandler.ResetFailures(s7Config.DeviceName, typeof(InitialConnectionFailedException));
            }

            _healthMetrics.RecordConnectionStateChange(s7Config.DeviceName, connected);

            DateTime lastReconnectAttempt = DateTime.MinValue;
            int reconnectDelaySeconds = 5;
            const int MaxReconnectDelaySeconds = 60;
            int reconnectAttemptCount = 0;
            int pointsWrittenThisPeriod = 0;
            DateTime lastHealthLogTime = DateTime.MinValue;

            while (!stoppingToken.IsCancellationRequested)
            {
                if (_exceptionHandler.IsCircuitBreakerTripped(s7Config.DeviceName)
                    && communication.IsConnected)
                {
                    await Task.Delay(5000, stoppingToken);
                    continue;
                }

                if ((DateTime.Now - lastHealthLogTime).TotalSeconds >= 30)
                {
                    _logger.LogInformation(
                        "【健康检查·S7】{Device} 状态: {Status} | 本周期写入: {Count}",
                        s7Config.DeviceName,
                        communication.IsConnected ? "已连接" : "断开",
                        pointsWrittenThisPeriod);
                    lastHealthLogTime = DateTime.Now;
                    pointsWrittenThisPeriod = 0;
                }

                if (!communication.IsConnected)
                {
                    _healthMetrics.RecordConnectionStateChange(
                        s7Config.DeviceName, false, "SIEMENS_S7", "LinkLost");

                    if ((DateTime.Now - lastReconnectAttempt).TotalSeconds >= reconnectDelaySeconds)
                    {
                        _healthMetrics.RecordReconnectAttempt(s7Config.DeviceName);
                        reconnectAttemptCount++;
                        lastReconnectAttempt = DateTime.Now;
                        var reconnected = await communication.ReconnectAsync();
                        if (reconnected)
                        {
                            reconnectDelaySeconds = 5;
                            reconnectAttemptCount = 0;
                            _healthMetrics.RecordConnectionStateChange(
                                s7Config.DeviceName, true, "SIEMENS_S7", "Reconnected");
                            _exceptionHandler.ClearDeviceState(s7Config.DeviceName);
                            _logger.LogInformation(LogEvents.ReconnectSuccess,
                                "西门子重连成功 → {Device}", s7Config.DeviceName);
                        }
                        else
                        {
                            reconnectDelaySeconds = Math.Min(reconnectDelaySeconds * 2, MaxReconnectDelaySeconds);
                            _healthMetrics.RecordConnectionStateChange(
                                s7Config.DeviceName, false, "SIEMENS_S7", "ReconnectFailed");
                        }
                    }
                    await Task.Delay(s7Config.PollingIntervalMs, stoppingToken);
                    continue;
                }

                var pointsToWrite = new List<TimeSeriesPoint>();
                var collectionStopwatch = Stopwatch.StartNew();
                using var cycleContext = _logContext.BeginOperation("CollectionCycle", s7Config.DeviceName);

                try
                {
                    var signals = s7Config.Signals?.Where(s => s.Enable).ToList() ?? new List<SiemensSignalConfig>();
                    // 批量读取：显著降低逐点往返导致的卡顿
                    Dictionary<long, object?> batchValues;
                    try
                    {
                        batchValues = await communication.ReadSignalsBatchAsync(signals);
                    }
                    catch (Exception batchEx)
                    {
                        _logger.LogWarning(batchEx, "S7 批量读取异常 → {Device}，本周期跳过", s7Config.DeviceName);
                        batchValues = new Dictionary<long, object?>();
                    }

                    foreach (var signal in signals)
                    {
                        if (!batchValues.TryGetValue(signal.Id, out var value))
                            continue;

                        var isString = SiemensCommunication.IsStringDataType(signal.DataType);
                        // 非字符串读取失败为 null 时跳过；字符串允许空串
                        if (value == null)
                        {
                            if (!isString) continue;
                            value = string.Empty;
                        }

                        bool isAlarm = false;
                        double numericValue = 0;
                        bool isNumeric = false;
                        if (!isString)
                        {
                            if (value is bool b)
                            {
                                numericValue = b ? 1 : 0;
                                isNumeric = true;
                            }
                            else if (value is IConvertible)
                            {
                                try
                                {
                                    numericValue = Convert.ToDouble(value);
                                    isNumeric = true;
                                }
                                catch
                                {
                                    isNumeric = false;
                                }
                            }
                        }

                        if (isNumeric && signal.EnableAlarm)
                        {
                            if (signal.MinValue.HasValue && numericValue < signal.MinValue.Value)
                                isAlarm = true;
                            if (signal.MaxValue.HasValue && numericValue > signal.MaxValue.Value)
                                isAlarm = true;
                        }

                        // 始终监控布尔报警（报警阈值页：BoolTrue/BoolFalse 且未绑记录窗口）
                        if (isNumeric &&
                            _eventTriggerEngine.TryGetContinuousBoolAlarm(
                                s7Config.DeviceName, signal.Id, out var boolAlarm) &&
                            boolAlarm != null)
                        {
                            var boolMet = string.Equals(boolAlarm.Condition, "BoolFalse", StringComparison.OrdinalIgnoreCase)
                                ? numericValue < 0.5
                                : numericValue >= 0.5;
                            if (boolMet)
                            {
                                isAlarm = true;
                                if (_eventTriggerEngine.TryBeginContinuousBoolAlarm(s7Config.DeviceName, signal.Id))
                                {
                                    var signalId = signal.Id;
                                    var signalName = signal.SignalName;
                                    var valueCapture = numericValue;
                                    var configCapture = boolAlarm;
                                    var deviceName = s7Config.DeviceName;
                                    var deviceType = s7Config.DeviceType ?? "SIEMENS_S7";
                                    _ = Task.Run(async () =>
                                    {
                                        try
                                        {
                                            await _alarmService.RecordContinuousAlarmAsync(
                                                deviceName,
                                                deviceType,
                                                signalId,
                                                signalName,
                                                valueCapture,
                                                configCapture);
                                        }
                                        catch (Exception ex)
                                        {
                                            _logger.LogError(ex, "记录 S7 布尔报警失败");
                                        }
                                    });
                                }
                            }
                            else
                            {
                                _eventTriggerEngine.EndContinuousBoolAlarm(s7Config.DeviceName, signal.Id);
                            }
                        }

                        var addressRaw = DeviceSignalMapper.BuildSiemensAddressRaw(signal);
                        string fieldName;
                        object fieldValue;
                        if (isString)
                        {
                            fieldName = "value_str";
                            fieldValue = value?.ToString() ?? "";
                        }
                        else if (value is bool bb)
                        {
                            fieldName = "value";
                            fieldValue = bb ? 1.0 : 0.0;
                        }
                        else
                        {
                            fieldName = "value";
                            try { fieldValue = Convert.ToDouble(value ?? 0); }
                            catch { fieldValue = 0.0; }
                        }

                        var point = new TimeSeriesPoint
                        {
                            Measurement = "robot_signal",
                            Tags = new Dictionary<string, string>
                            {
                                ["device_name"] = s7Config.DeviceName,
                                ["signal_name"] = signal.SignalName,
                                ["address_type"] = signal.AddressType ?? "DB",
                                ["address"] = signal.StartByte.ToString(),
                                ["address_raw"] = addressRaw,
                                ["is_alarm"] = isAlarm.ToString().ToLowerInvariant()
                            },
                            Fields = new Dictionary<string, object> { [fieldName] = fieldValue },
                            Timestamp = DateTime.UtcNow
                        };

                        var activeSession = _eventTriggerEngine.GetActiveSession(s7Config.DeviceName);
                        if (activeSession != null)
                            point.Tags["session_id"] = activeSession.SessionId;

                        await _eventPublisher.PublishAsync(new SignalChangedEvent
                        {
                            DeviceName = s7Config.DeviceName,
                            SignalName = signal.SignalName,
                            AddressType = signal.AddressType ?? "DB",
                            Address = signal.StartByte,
                            Value = value,
                            Timestamp = DateTime.UtcNow
                        }, stoppingToken);

                        pointsToWrite.Add(point);
                    }

                    collectionStopwatch.Stop();

                    _healthMetrics.RecordCollectionCycle(
                        s7Config.DeviceName,
                        pointsToWrite.Count,
                        collectionStopwatch.Elapsed.TotalMilliseconds);

                    if (pointsToWrite.Count > 0)
                    {
                        await PublishRealtimeAsync(s7Config, pointsToWrite, stoppingToken);

                        try
                        {
                            await _timeSeriesWriter.WritePointsAsync(pointsToWrite, stoppingToken);
                            pointsWrittenThisPeriod += pointsToWrite.Count;
                        }
                        catch (Exception writeEx)
                        {
                            _logger.LogError(writeEx, "S7 Influx 写入入队失败 → {Device}", s7Config.DeviceName);
                            _healthMetrics.RecordWriteFailure(s7Config.DeviceName, pointsToWrite.Count);
                        }
                    }

                    cycleContext.Success(new Dictionary<string, object>
                    {
                        ["SignalsCollected"] = pointsToWrite.Count
                    });
                }
                catch (Exception ex)
                {
                    cycleContext.Failure(ex);
                    _exceptionHandler.HandleException(ex, s7Config.DeviceName, "采集循环");
                    _healthMetrics.RecordException(s7Config.DeviceName, ex);
                }

                await Task.Delay(s7Config.PollingIntervalMs, stoppingToken);
            }

            deviceContext.Success(new Dictionary<string, object> { ["FinalStatus"] = "Stopped" });
            _logger.LogInformation(LogEvents.ServiceStopped,
                "西门子采集器已停止: {DeviceName}", s7Config.DeviceName);
        }

        private async Task PublishRealtimeAsync(
            SiemensConfig config,
            IReadOnlyCollection<TimeSeriesPoint> points,
            CancellationToken ct)
        {
            try
            {
                var payload = new RealtimeSignalBatchDto
                {
                    DeviceName = config.DeviceName,
                    DeviceType = "SIEMENS_S7",
                    Timestamp = DateTime.UtcNow,
                    Signals = points.Select(point =>
                    {
                        int.TryParse(point.Tags.GetValueOrDefault("address"), out var address);
                        object? value = null;
                        if (point.Fields.TryGetValue("value", out var numericValue))
                            value = numericValue;
                        else if (point.Fields.TryGetValue("value_str", out var stringValue))
                            value = stringValue;
                        return new RealtimeSignalValueDto
                        {
                            SignalName = point.Tags.GetValueOrDefault("signal_name") ?? "",
                            AddressType = point.Tags.GetValueOrDefault("address_type") ?? "",
                            Address = address,
                            AddressRaw = point.Tags.GetValueOrDefault("address_raw"),
                            Value = value,
                            IsAlarm = string.Equals(
                                point.Tags.GetValueOrDefault("is_alarm"), "true",
                                StringComparison.OrdinalIgnoreCase),
                            SessionId = point.Tags.GetValueOrDefault("session_id"),
                            SnapshotId = point.Tags.GetValueOrDefault("snapshot_id")
                        };
                    }).ToList()
                };

                var groupName = DataCollectionHub.GetDeviceGroupName(config.DeviceName);
                await _hubContext.Clients.Group(groupName).ReceiveSignalData(payload);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SignalR] S7 推送失败 Device={Device}", config.DeviceName);
            }
        }
    }
}
