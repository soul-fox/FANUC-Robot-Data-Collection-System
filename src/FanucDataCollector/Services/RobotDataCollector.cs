using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services
{
    public class RobotDataCollector : IRobotDataCollector
    {
        private readonly ILogger<RobotDataCollector> _logger;

        public RobotDataCollector(ILogger<RobotDataCollector> logger)
        {
            _logger = logger;
        }

        public async Task StartCollectingAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("数据采集服务已启动");

            // TODO: 后面在这里接入 FRRJIF 采集逻辑
            while (!stoppingToken.IsCancellationRequested)
            {
                // 暂时先空转，后面替换成真实采集逻辑
                await Task.Delay(2000, stoppingToken);
            }
        }

        public Task StopCollectingAsync()
        {
            _logger.LogInformation("数据采集服务已停止");
            return Task.CompletedTask;
        }
    }
}
