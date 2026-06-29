using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FanucDataCollector.Options;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services
{
    public class RobotDataCollector : IRobotDataCollector
    {
        private readonly ILogger<RobotDataCollector> _logger;
        private readonly IOptionsMonitor<CollectorOptions> _options;

        public RobotDataCollector(ILogger<RobotDataCollector> logger , IOptionsMonitor<CollectorOptions> options)
        {
            _logger = logger;
            _options = options;
        }

        public async Task StartCollectingAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("数据采集服务已启动");

            // TODO: 后面在这里接入 FRRJIF 采集逻辑
            while (!stoppingToken.IsCancellationRequested)
            {
                var currentOptions = _options.CurrentValue;

                if (!currentOptions.EnableCollection)
                {
                    _logger.LogWarning("数据采集已禁用，暂停采集...");
                    // 暂时先空转，后面替换成真实采集逻辑
                    await Task.Delay(2000, stoppingToken);
                    continue;
                }
                // TODO: 后面在这里接入真实的数据采集逻辑（FRRJIF / PLC）
                _logger.LogInformation("正在采集数据... 当前采集周期: {Interval}ms",
                    currentOptions.PollingIntervalMs);

                await Task.Delay(currentOptions.PollingIntervalMs, stoppingToken);
            }
        }

        public Task StopCollectingAsync()
        {
            _logger.LogInformation("数据采集服务已停止");
            return Task.CompletedTask;
        }
    }
}
