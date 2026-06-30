using FanucDataCollector.Options;
using FanucDataCollector.Services;
using Microsoft.Extensions.Options;

namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly DeviceCollectionOptions _options;
    private readonly DeviceCollectorFactory _factory;

    public Worker(
        IOptions<DeviceCollectionOptions> options,
        DeviceCollectorFactory factory,
        ILogger<Worker> logger)
    {
        _options = options.Value;
        _factory = factory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("=== work服务启动 ===");

        var enabledDevices = _options.Devices?
            .Where(x => x.Enable)
            .ToList() ?? new List<DeviceConfigDto>();

        _logger.LogInformation("启用的设备数量: {Count}", enabledDevices.Count);

        if (!enabledDevices.Any())
        {
            _logger.LogWarning("没有启用的设备，服务退出");
            return;
        }

        var tasks = new List<Task>();

        foreach (var device in enabledDevices)
        {
            try
            {
                var collector = _factory.Create(device.DeviceType);
                tasks.Add(collector.StartAsync(device, stoppingToken));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建设备采集器失败: {DeviceType} - {DeviceName}",
                    device.DeviceType, device.DeviceName);
            }
        }

        await Task.WhenAll(tasks);
    }
}