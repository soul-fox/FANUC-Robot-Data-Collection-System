using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FanucDataCollector.Services.TimeSeries;

namespace FanucDataCollector.Services.Fanuc
{
    public  class FanucCollector : IDeviceCollector
    {
        private readonly ILogger<FanucCollector> _logger;
        private readonly FanucRobotManager _robotManager;
        private readonly ITimeSeriesWriter _timeSeriesWriter;

        public FanucCollector(ILogger<FanucCollector> logger,
            FanucRobotManager robotManager,
            ITimeSeriesWriter timeSeriesWriter)
        {
            _logger = logger;
            _robotManager = robotManager;
            _timeSeriesWriter = timeSeriesWriter;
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

            // 确保机器人已连接（由 FanucRobotManager 管理）
            //if (!communication.IsConnected)
            //{
            //    _logger.LogWarning("机器人未连接，尝试重新连接 → {DeviceName}", fanucConfig.DeviceName);
            //    bool connected = await communication.ConnectAsync(fanucConfig.Ip);
            //    if (!connected)
            //    {
            //        _logger.LogError("无法连接到机器人: {DeviceName} ({IP})", fanucConfig.DeviceName, fanucConfig.Ip);
            //        return;
            //    }
            //}

            _logger.LogInformation("FANUC 采集器已就绪，开始采集 → {DeviceName}", fanucConfig.DeviceName);


            while (!stoppingToken.IsCancellationRequested)
            {
                if (!config.Enable)
                {
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                try
                {
                    if (fanucConfig.Signals == null || !fanucConfig.Signals.Any())
                    {
                        await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
                        continue;
                    }

                    foreach (var signal in fanucConfig.Signals)
                    {
                        if (!signal.EnableAlarm) continue; // 只采集启用了报警的信号（可根据需求调整）

                        object value = null;
                        bool isAlarm = false;

                        switch (signal.AddressType?.ToUpper())
                        {
                            case "DI":
                                value = await communication.ReadDIAsync(signal.Address);
                                break;
                            case "DO":
                                value = await communication.ReadDOAsync(signal.Address);
                                break;
                            case "GI":
                                value = await communication.ReadGIAsync(signal.Address);
                                break;
                            case "GO":
                                value = await communication.ReadGOAsync(signal.Address);
                                break;
                            case "UI":
                                value = await communication.ReadUIAsync(signal.Address);
                                break;
                            case "UO":
                                value = await communication.ReadUOAsync(signal.Address);
                                break;
                            // R 和 PR 后续再实现（需要 DataTable）
                            default:
                                continue;
                        }

                        // 判断是否超出安全范围
                        if (value is IConvertible convertible)
                        {
                            double numericValue = convertible.ToDouble(null);
                            if (numericValue < signal.MinValue || numericValue > signal.MaxValue)
                            {
                                isAlarm = true;
                            }
                        }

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
                            Fields = new Dictionary<string, object>
                            {
                                ["value"] = value ?? 0
                            },
                            Timestamp = DateTime.UtcNow
                        };

                        await _timeSeriesWriter.WritePointAsync(point, stoppingToken);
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
