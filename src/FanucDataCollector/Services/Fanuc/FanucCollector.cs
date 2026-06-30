using FanucDataCollector.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FanucDataCollector.Services;

namespace FanucDataCollector.Services.Fanuc
{
    public  class FanucCollector : IDeviceCollector
    {
        private readonly ILogger<FanucCollector> _logger;

        public FanucCollector(ILogger<FanucCollector> logger)
        {
            _logger = logger;
        }

        public async Task StartAsync(DeviceConfigDto config, CancellationToken stoppingToken)
        {
            _logger.LogInformation("启动 FANUC 采集器: {DeviceName}", config.DeviceName);

            while (!stoppingToken.IsCancellationRequested)
            {
                if (!config.Enable)
                {
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                _logger.LogInformation("FANUC 正在采集 → IP: {Ip}, 周期: {Interval}ms",
                    config.Ip, config.PollingIntervalMs);

                // TODO: 接入真实 FRRJIF 逻辑
                await Task.Delay(config.PollingIntervalMs, stoppingToken);
            }
        }
    }
}
