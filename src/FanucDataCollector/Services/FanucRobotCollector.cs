using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FanucDataCollector.Options;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services
{
    public class FanucRobotCollector : IDeviceCollector
    {
        private readonly ILogger<FanucRobotCollector> _logger;
        private readonly IOptionsMonitor<CollectorOptions> _options;

        public FanucRobotCollector(
            ILogger<FanucRobotCollector> logger,
            IOptionsMonitor<CollectorOptions> options)
        {
            _logger = logger;
            _options = options;
        }

        public string DeviceType => "FANUC";

        public async Task StartAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("数据采集服务已启动");

            while (!stoppingToken.IsCancellationRequested)
            {
                var currentOptions = _options.CurrentValue;

                if (!currentOptions.EnableCollection)
                {
                    _logger.LogWarning("数据采集已禁用，暂停采集...");
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                // 记录当前使用的机器人配置（便于调试）
                _logger.LogInformation(
                    "FANUC 机器人配置 → IP: {Ip}, Port: {Port}, 采集周期: {Interval}ms",
                    currentOptions.RobotIp,
                    currentOptions.RobotPort,
                    currentOptions.PollingIntervalMs);

                // TODO: 后面在这里接入真实的数据采集逻辑（FRRJIF）
                _logger.LogInformation("正在采集数据... 当前采集周期: {Interval}ms",
                    currentOptions.PollingIntervalMs);

                await Task.Delay(currentOptions.PollingIntervalMs, stoppingToken);
            }
        }

        public Task StopAsync()
        {
            _logger.LogInformation("数据采集服务已停止");
            return Task.CompletedTask;
        }
    }
}
