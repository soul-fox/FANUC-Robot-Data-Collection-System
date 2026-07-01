using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.TimeSeries;
using Microsoft.Extensions.Options;

namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DeviceCollectorFactory _factory;

    private readonly IDeviceConfigurationService _configService;
    private readonly FanucCommunication _fanucCommunication;   // 临时用于测试
    public Worker(
        IServiceScopeFactory scopeFactory,
        DeviceCollectorFactory factory,
        IDeviceConfigurationService configService,        // 新增
        FanucCommunication fanucCommunication,           // 临时注入
        ILogger<Worker> logger)
    {
        _scopeFactory = scopeFactory;
        _factory = factory;
        _configService = configService;                  // 新增
        _fanucCommunication = fanucCommunication;        // 临时
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("=== work服务启动 ===");


        // ==================== FRRJIF 真实连接测试 ====================
        try
        {
            var testEnabledDevices = await _configService.GetAllEnabledDevicesAsync();

            var fanucConfig = testEnabledDevices
                .OfType<FanucDataCollector.Options.Fanuc.FanucConfig>()
                .FirstOrDefault(x => x.Enable);

            if (fanucConfig != null)
            {
                _logger.LogInformation("【连接测试】准备连接机器人 → {DeviceName} ({IP})",
                    fanucConfig.DeviceName, fanucConfig.Ip);

                bool connected = await _fanucCommunication.ConnectAsync(fanucConfig.Ip);

                if (connected)
                {
                    _logger.LogInformation("【连接测试成功】机器人已成功连接 → {DeviceName}", fanucConfig.DeviceName);
                }
                else
                {
                    _logger.LogWarning("【连接测试失败】机器人连接失败 → {DeviceName} ({IP})",
                        fanucConfig.DeviceName, fanucConfig.Ip);
                }
            }
            else
            {
                _logger.LogWarning("【连接测试】数据库中未找到启用的 FANUC 机器人配置");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "【连接测试】发生异常");
        }
        // ============================================================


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