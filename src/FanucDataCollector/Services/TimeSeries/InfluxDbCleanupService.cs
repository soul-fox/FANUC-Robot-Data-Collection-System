using InfluxDB.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// InfluxDB 连接清理服务（确保程序退出时正确释放连接）
    /// </summary>
    public class InfluxDbCleanupService : IHostedService
    {
        private readonly InfluxDBClient? _influxClient;
        private readonly ILogger<InfluxDbCleanupService> _logger;

        public InfluxDbCleanupService(
            InfluxDBClient? influxClient,
            ILogger<InfluxDbCleanupService> logger)
        {
            _influxClient = influxClient;
            _logger = logger;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            // 启动时无需操作
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (_influxClient != null)
            {
                _logger.LogInformation("正在释放 InfluxDB 连接...");

                try
                {
                    // 等待最后的写入完成（预留时间）
                    await Task.Delay(1000, cancellationToken);

                    _influxClient.Dispose();

                    _logger.LogInformation("✅ InfluxDB 连接已释放");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "释放 InfluxDB 连接时发生异常");
                }
            }

            return;
        }
    }
}