using FanucDataCollector.Options;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Services;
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

        public FanucCollector(ILogger<FanucCollector> logger)
        {
            _logger = logger;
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
            _logger.LogInformation("信号数量: {Count}", fanucConfig.Signals?.Count ?? 0);


            // 打印当前要采集的信号列表（验证数据库配置是否正确）
            if (fanucConfig.Signals != null && fanucConfig.Signals.Any())
            {
                foreach (var signal in fanucConfig.Signals)
                {
                    _logger.LogInformation("待采集信号 → {SignalName} | {AddressType}[{Address}] | {DataType}",
                        signal.SignalName, signal.AddressType, signal.Address, signal.DataType);
                }
            }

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
