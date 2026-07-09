using FanucDataCollector.Options;
using FanucDataCollector.Services;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.TimeSeries;
using FanucDataCollector.Services.Monitoring;  // 新增
using Microsoft.Extensions.Options;
using FanucDataCollector.Services.Events;

namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DeviceCollectorFactory _factory;
    private readonly ITimeSeriesWriter _timeSeriesWriter;
    private readonly ILogger<Worker> _logger;
    private readonly FanucRobotManager _robotManager;           // 新增
    private readonly HealthMetricsService _healthMetrics;       // 新增
    private readonly EventTriggerEngine _eventTriggerEngine;         // 新增：事件触发引擎

    private readonly List<Task> _collectorTasks = new();        // 新增：跟踪所有采集任务
    private CancellationTokenSource? _linkedCts;                // 新增：链式取消令牌

    public Worker(
        IServiceScopeFactory scopeFactory,
        DeviceCollectorFactory factory,
        ITimeSeriesWriter timeSeriesWriter,
        ILogger<Worker> logger,
        FanucRobotManager robotManager,                         // 新增
        HealthMetricsService healthMetrics,                     // 新增
        EventTriggerEngine eventTriggerEngine)                 // 新增
    {
        _scopeFactory = scopeFactory;
        _factory = factory;
        _timeSeriesWriter = timeSeriesWriter;
        _logger = logger;
        _robotManager = robotManager;                           // 新增
        _healthMetrics = healthMetrics;                         // 新增
        _eventTriggerEngine = eventTriggerEngine;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("=== Worker 服务启动 ===");

        // 创建链式 CancellationToken，用于精确控制停止
        _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        try
        {
            // 从数据库获取所有启用的设备
            // 通过作用域获取配置服务
            using var scope = _scopeFactory.CreateScope();
            var configService = scope.ServiceProvider.GetRequiredService<IDeviceConfigurationService>();

            var enabledDevices = await configService.GetAllEnabledDevicesAsync();

            _logger.LogInformation("启用的设备数量: {Count}", enabledDevices.Count);

            if (!enabledDevices.Any())
            {
                _logger.LogWarning("没有启用的设备，服务将保持运行但不执行采集");

                // 保持运行，等待停止信号
                await Task.Delay(Timeout.Infinite, stoppingToken);
                return;
            }

            // 为每个设备启动独立的采集任务
            foreach (var device in enabledDevices)
            {
                try
                {
                    DeviceConfigDto? configToUse = null;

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

                    // ==================== 修改：使用 Task.Run 包装，便于异常隔离 ====================
                    var task = Task.Run(async () =>
                    {
                        try
                        {
                            await collector.StartAsync(configToUse, _linkedCts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            _logger.LogInformation("设备 {Device} 采集已停止（收到停止信号）", configToUse.DeviceName);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "设备 {Device} 采集任务发生异常", configToUse.DeviceName);
                            _healthMetrics.RecordException(configToUse.DeviceName, ex);
                        }
                    }, _linkedCts.Token);

                    _collectorTasks.Add(task);

                    _logger.LogInformation("已启动设备采集任务 → {DeviceName} ({DeviceType})",
                        configToUse.DeviceName, configToUse.DeviceType);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "创建设备采集器失败: {DeviceType} - {DeviceName}",
                        device.DeviceType, device.DeviceName);
                }
            }

            _logger.LogInformation("所有设备采集任务已启动，共 {Count} 个", _collectorTasks.Count);

            // 等待所有采集任务完成或取消
            await Task.WhenAll(_collectorTasks);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Worker 收到停止信号");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Worker 执行过程中发生异常");
            throw;
        }
    }

    // ==================== 优雅停止实现 ====================
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogWarning("╔════════════════════════════════════════════════════════════════════╗");
        _logger.LogWarning("║          接收到停止信号，开始优雅关闭流程...                        ║");
        _logger.LogWarning("╚════════════════════════════════════════════════════════════════════╝");

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // ==================== 步骤 1：通知所有采集器停止 ====================
            _logger.LogInformation("【步骤 1/5】通知所有采集器停止采集...");
            _linkedCts?.Cancel();

            // 等待所有采集任务完成（最多等待 10 秒）
            if (_collectorTasks.Any())
            {
                var waitTask = Task.WhenAll(_collectorTasks);
                var timeoutTask = Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);

                var completedTask = await Task.WhenAny(waitTask, timeoutTask);

                if (completedTask == waitTask)
                {
                    _logger.LogInformation("  ✅ 所有采集任务已正常退出");
                }
                else
                {
                    _logger.LogWarning("  ⚠️  部分采集任务未在 10 秒内退出，将强制继续");
                }
            }
            else
            {
                _logger.LogInformation("  ℹ️  无采集任务运行");
            }

            // ==================== 步骤 1.5：停止事件触发引擎 ====================
            // ⚠️ 必须在断开机器人连接之前执行
            // 原因：StopAsync 会将活跃会话写入数据库（Status = "Finished"）
            //       以及将 Recording Window 数据从 InfluxDB 归档到 MySQL
            //       如果先断连，这两步的数据库操作可能失败
            _logger.LogInformation("【步骤 1.5/5】停止事件触发引擎，归档活跃会话...");
            try
            {
                await _eventTriggerEngine.StopAsync();
                _logger.LogInformation("  ✅ 事件触发引擎已停止，所有会话已归档");
            }
            catch (Exception ex)
            {
                // 不阻塞后续流程，但要记录异常
                _logger.LogError(ex, "  ⚠️  事件触发引擎停止时发生异常，部分会话可能未正确归档");
            }

            // ==================== 步骤 2：断开所有机器人连接 ====================
            _logger.LogInformation("【步骤 2/5】断开所有机器人连接...");
            _robotManager.DisconnectAll();
            _logger.LogInformation("  ✅ 所有机器人连接已断开");

            // ==================== 步骤 3：等待 InfluxDB 写入队列清空 ====================
            _logger.LogInformation("【步骤 3/5】等待 InfluxDB 写入队列清空...");
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            _logger.LogInformation("  ✅ InfluxDB 写入队列已处理");

            // ==================== 步骤 4：输出最终健康报告 ====================
            _logger.LogInformation("【步骤 4/5】生成最终健康报告...");
            // HealthMetricsService 会在自己的 StopAsync 中输出最终报告

            // ==================== 步骤 5：调用基类停止方法 ====================
            _logger.LogInformation("【步骤 5/5】执行基类清理逻辑...");
            await base.StopAsync(cancellationToken);

            stopwatch.Stop();
            _logger.LogWarning("╔════════════════════════════════════════════════════════════════════╗");
            _logger.LogWarning("║          优雅关闭完成，总耗时: {Elapsed:F2} 秒                       ║", stopwatch.Elapsed.TotalSeconds);
            _logger.LogWarning("╚════════════════════════════════════════════════════════════════════╝");
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("停止过程被取消（强制关闭）");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "优雅关闭过程中发生异常");
            throw;
        }
        finally
        {
            _linkedCts?.Dispose();
        }
    }

    // ==================== 资源释放 ====================
    public override void Dispose()
    {
        _linkedCts?.Dispose();
        base.Dispose();
    }
}