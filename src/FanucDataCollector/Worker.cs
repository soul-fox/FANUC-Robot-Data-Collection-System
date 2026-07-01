using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.TimeSeries;
using Microsoft.Extensions.Options;

namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DeviceCollectorFactory _factory;
    private readonly ITimeSeriesWriter _timeSeriesWriter;
    private readonly ILogger<Worker> _logger;

    public Worker(
        IServiceScopeFactory scopeFactory,
        DeviceCollectorFactory factory,
        ITimeSeriesWriter timeSeriesWriter,
        ILogger<Worker> logger)
    {
        _scopeFactory = scopeFactory;
        _factory = factory;
        _timeSeriesWriter = timeSeriesWriter;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("=== work服务启动 ===");

        // 从数据库获取所有启用的设备
        // 通过作用域获取配置服务
        using var scope = _scopeFactory.CreateScope();
        var configService = scope.ServiceProvider.GetRequiredService<IDeviceConfigurationService>();


        

        var enabledDevices = await configService.GetAllEnabledDevicesAsync();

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
                DeviceConfigDto configToUse = null;

                if (device.DeviceType == "FANUC")
                {
                    configToUse = await configService.GetFanucConfigAsync(device.DeviceName);
                }
                // 后面加西门子时可以继续扩展：
                // else if (device.DeviceType == "SIEMENS_S7")
                // {
                //     configToUse = await configService.GetSiemensConfigAsync(device.DeviceName);
                // }

                if (configToUse == null)
                {
                    _logger.LogWarning("未找到设备配置: {DeviceType} - {DeviceName}",
                        device.DeviceType, device.DeviceName);
                    continue;
                }

                var collector = _factory.Create(device.DeviceType);
                tasks.Add(collector.StartAsync(configToUse, stoppingToken));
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