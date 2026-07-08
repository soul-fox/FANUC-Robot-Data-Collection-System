using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.TimeSeries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Fanuc
{
    public  class FanucCollector : IDeviceCollector
    {
        private readonly ILogger<FanucCollector> _logger;
        private readonly FanucRobotManager _robotManager;
        private readonly ITimeSeriesWriter _timeSeriesWriter;
        private readonly IEventPublisher _eventPublisher;
        private readonly EventTriggerEngine _eventTriggerEngine;

        public FanucCollector(ILogger<FanucCollector> logger,
            FanucRobotManager robotManager,
            ITimeSeriesWriter timeSeriesWriter,
            IEventPublisher eventPublisher,
            EventTriggerEngine eventTriggerEngine)
        {
            _logger = logger;
            _robotManager = robotManager;
            _timeSeriesWriter = timeSeriesWriter;
            _eventPublisher = eventPublisher;
            _eventTriggerEngine = eventTriggerEngine;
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

            _logger.LogInformation("启动 FANUC 采集器: {DeviceName}", config.DeviceName);

            // ==================== 获取或创建机器人通信对象 ====================
            var communication = _robotManager.GetOrCreate(fanucConfig);

            // 启动时确保连接（封装在 Manager 里）
            bool connected = await _robotManager.EnsureConnectedAsync(fanucConfig);
            if (!connected)
            {
                _logger.LogWarning("启动时连接失败，将进入自动重连流程 → {DeviceName}", fanucConfig.DeviceName);
            }

            // ==================== 注册 R 和 PR（根据 MySQL 配置动态注册） ====================
            if (connected)
            {
                bool registered = await communication.RegisterSignalsAsync(fanucConfig.Signals);
                if (registered)
                {
                    _logger.LogInformation("R/PR 信号注册成功 → {DeviceName}", fanucConfig.DeviceName);
                }
                else
                {
                    _logger.LogWarning("R/PR 信号注册失败 → {DeviceName}", fanucConfig.DeviceName);
                }
            }

            _logger.LogInformation("FANUC 采集器已就绪，开始采集 → {DeviceName}", fanucConfig.DeviceName);


            // ==================== 重连策略相关 ====================
            DateTime lastReconnectAttempt = DateTime.MinValue;
            int reconnectDelaySeconds = 5;                    // 初始重连等待时间
            const int MaxReconnectDelaySeconds = 60;          // 最大重连等待时间
            int reconnectAttemptCount = 0;                    // 连续重连次数

            // ==================== 周期性健康检查日志 ====================
            DateTime lastHealthLogTime = DateTime.MinValue;
            const int HealthLogIntervalSeconds = 30;     // 每30秒输出一次健康状态
            int pointsWrittenThisPeriod = 0;             // 本周期写入的数据条数

            while (!stoppingToken.IsCancellationRequested)
            {

                // ==================== 周期性健康检查日志 ====================
                if ((DateTime.Now - lastHealthLogTime).TotalSeconds >= HealthLogIntervalSeconds)
                {
                    string status = communication.IsConnected
                        ? "已连接"
                        : $"断开中（重连等待 {reconnectDelaySeconds}s）";

                    _logger.LogInformation(
                        "【健康检查】状态: {Status} | 本周期写入: {Count} 条 | 重连次数: {ReconnectCount}",
                        status, pointsWrittenThisPeriod, reconnectAttemptCount);

                    // 重置计数
                    lastHealthLogTime = DateTime.Now;
                    pointsWrittenThisPeriod = 0;
                }



                // ==================== 自动重连逻辑（指数退避） ====================
                if (!communication.IsConnected)
                {
                    TimeSpan timeSinceLastAttempt = DateTime.Now - lastReconnectAttempt;

                    if (timeSinceLastAttempt.TotalSeconds >= reconnectDelaySeconds)
                    {
                        reconnectAttemptCount++;
                        _logger.LogWarning("检测到机器人断开连接，第 {Attempt} 次尝试重连 → {DeviceName}",
                            reconnectAttemptCount, fanucConfig.DeviceName);

                        lastReconnectAttempt = DateTime.Now;

                        bool reconnected = await communication.ReconnectAsync();

                        if (reconnected)
                        {
                            _logger.LogInformation("机器人重连成功 → {DeviceName}（共尝试 {Attempt} 次）",
                                fanucConfig.DeviceName, reconnectAttemptCount);

                            // 重置重连参数
                            reconnectAttemptCount = 0;
                            reconnectDelaySeconds = 5;
                        }
                        else
                        {
                            // 指数退避
                            reconnectDelaySeconds = Math.Min(reconnectDelaySeconds * 2, MaxReconnectDelaySeconds);
                            _logger.LogWarning("机器人重连失败，将在 {Delay} 秒后重试 → {DeviceName}",
                                reconnectDelaySeconds, fanucConfig.DeviceName);
                        }
                    }

                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                // ==================== 正常采集逻辑 ====================
                var pointsToWrite = new List<TimeSeriesPoint>();

                try
                {
                    if (fanucConfig.Signals == null || !fanucConfig.Signals.Any())
                    {
                        await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
                        continue;
                    }

                    foreach (var signal in fanucConfig.Signals)
                    {
                        if (!signal.EnableAlarm) continue;

                        object value = null;
                        bool isAlarm = false;

                        switch (signal.AddressType?.ToUpper())
                        {
                            case "DI": value = await communication.ReadDIAsync(signal.Address); break;
                            case "DO": value = await communication.ReadDOAsync(signal.Address); break;
                            case "GI": value = await communication.ReadGIAsync(signal.Address); break;
                            case "GO": value = await communication.ReadGOAsync(signal.Address); break;
                            case "UI": value = await communication.ReadUIAsync(signal.Address); break;
                            case "UO": value = await communication.ReadUOAsync(signal.Address); break;
                            // ==================== 新增：R ====================
                            case "R": value = await communication.ReadRAsync(signal.Address); break;
                            // ==================== 新增：PR Joint ====================
                            case "PR_JOINT":
                                var prJoint = await communication.ReadPR_JointAsync(signal.Address);
                                value = string.Join(",", prJoint);
                                // PR 不做简单数值报警（是6个值）
                                break;
                            // ==================== 新增：PR Joint ====================
                            case "PR_WORLD":
                                var prWorld = await communication.ReadPR_WorldAsync(signal.Address);
                                value = string.Join(",", prWorld);
                                // PR 不做简单数值报警
                                break;
                            default: continue;
                        }

                        // ==================== 只有单个数值类型的信号才做报警判断 ====================
                        if (value is IConvertible convertible &&
                            signal.AddressType?.ToUpper() != "PR_JOINT" &&
                            signal.AddressType?.ToUpper() != "PR_WORLD")
                        {
                            double numericValue = convertible.ToDouble(null);
                            if (numericValue < signal.MinValue || numericValue > signal.MaxValue)
                            {
                                isAlarm = true;
                            }
                        }


                        /// ==================== 构建 InfluxDB 写入值 ====================
                        string fieldName;
                        object fieldValue;

                        if (signal.AddressType?.ToUpper() is "PR_JOINT" or "PR_WORLD")
                        {
                            // PR 使用独立字段，避免类型冲突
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

                        // ==================== 关键：附加 session_id ====================
                        var activeSession = _eventTriggerEngine.GetActiveSession(fanucConfig.DeviceName);
                        if (activeSession != null)
                        {
                            point.Tags["session_id"] = activeSession.SessionId;
                        }

                        // ==================== 附加 snapshot_id（支持一个设备多个 Recording Window） ====================
                        var activeWindows = _eventTriggerEngine.GetActiveRecordingWindows(fanucConfig.DeviceName);
                        if (activeWindows.Any())
                        {
                            foreach (var win in activeWindows)
                            {
                                // 如果该窗口没有配置 record_signals，则跳过（或按需改为全量）
                                if (win.RecordSignalConfigIds == null || !win.RecordSignalConfigIds.Any())
                                    continue;

                                // 判断当前信号是否在需要归档的列表中
                                if (win.RecordSignalConfigIds.Contains(signal.Id))   // signal 是 FanucSignalConfig
                                {
                                    point.Tags["snapshot_id"] = win.SnapshotId.ToString();
                                    break; // 只要匹配到一个窗口就打标签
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
                        //=============================================================

                        pointsToWrite.Add(point);
                    }

                    if (pointsToWrite.Any())
                    {
                        await _timeSeriesWriter.WritePointsAsync(pointsToWrite, stoppingToken);
                        _logger.LogInformation("批量写入 InfluxDB 成功 → 本次共 {Count} 条数据", pointsToWrite.Count);

                        pointsWrittenThisPeriod += pointsToWrite.Count;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "采集过程中发生异常: {DeviceName}", fanucConfig.DeviceName);
                }

                await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
            }
        }
    }
}
