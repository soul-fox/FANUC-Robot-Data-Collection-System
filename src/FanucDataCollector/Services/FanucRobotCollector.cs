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
        private readonly IOptionsMonitor<DeviceCollectionOptions> _options;

        public FanucRobotCollector(
            ILogger<FanucRobotCollector> logger,
            IOptionsMonitor<DeviceCollectionOptions> options)
        {
            _logger = logger;
            _options = options;
        }

        public string DeviceType => "FANUC";

        public async Task StartAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("FANUC 数据采集服务已启动");

            while (!stoppingToken.IsCancellationRequested)
            {
                var config = _options.CurrentValue;

                // ==================== 临时诊断代码 ====================
                _logger.LogWarning("【诊断】Devices 数量: {Count}", config.Devices.Count);

                foreach (var device in config.Devices)
                {
                    _logger.LogWarning("【诊断】DeviceType: {Type}, Enable: {Enable}",
                        device.DeviceType, device.Enable);
                }
                // =====================================================

                if (!config.EnableCollection)
                {
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                // 查找 FANUC 配置
                var fanucConfig = config.Devices.OfType<FanucConfig>().FirstOrDefault(x => x.Enable);

                if (fanucConfig == null)
                {
                    _logger.LogWarning("未找到启用的 FANUC 配置");
                    await Task.Delay(2000, stoppingToken);
                    continue;
                }

                _logger.LogInformation(
                    "FANUC 配置 → IP: {Ip}, Port: {Port}, 周期: {Interval}ms",
                    fanucConfig.Ip, fanucConfig.Port, fanucConfig.PollingIntervalMs);

                // TODO: 接入真实 FRRJIF 逻辑
                _logger.LogInformation("正在采集数据...");

                await Task.Delay(fanucConfig.PollingIntervalMs, stoppingToken);
            }
        }

        public Task StopAsync()
        {
            _logger.LogInformation("数据采集服务已停止");
            return Task.CompletedTask;
        }
    }
}
