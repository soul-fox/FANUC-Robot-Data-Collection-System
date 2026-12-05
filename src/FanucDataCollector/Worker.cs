using FanucDataCollector.Services;
using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Fanuc;
using FanucDataCollector.Services.Monitoring;
using FanucDataCollector.Services.TimeSeries;

namespace FanucDataCollector;

/// <summary>
/// 后台采集宿主：委托 DeviceCollectionOrchestrator 管理各设备热启停。
/// </summary>
public class Worker : BackgroundService
{
    private readonly DeviceCollectionOrchestrator _orchestrator;
    private readonly FanucRobotManager _robotManager;
    private readonly EventTriggerEngine _eventTriggerEngine;
    private readonly QueuedTimeSeriesWriter _timeSeriesWriter;
    private readonly ILogger<Worker> _logger;

    public Worker(
        DeviceCollectionOrchestrator orchestrator,
        FanucRobotManager robotManager,
        EventTriggerEngine eventTriggerEngine,
        QueuedTimeSeriesWriter timeSeriesWriter,
        ILogger<Worker> logger)
    {
        _orchestrator = orchestrator;
        _robotManager = robotManager;
        _eventTriggerEngine = eventTriggerEngine;
        _timeSeriesWriter = timeSeriesWriter;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("=== Worker 服务启动 ===");

        _orchestrator.BindAppStopping(stoppingToken);

        try
        {
            await _orchestrator.StartAllEnabledAsync(stoppingToken).ConfigureAwait(false);

            var running = _orchestrator.GetRunningDeviceNames();
            if (running.Count == 0)
            {
                _logger.LogWarning("当前没有启用的设备在采集；可在配置页启用设备后热启动，无需重启服务");
            }
            else
            {
                _logger.LogInformation("初始采集任务已启动，共 {Count} 台: {Devices}",
                    running.Count, string.Join(", ", running));
            }

            // 保持宿主存活 + 30s 差集巡检：已启用但不在跑的设备补启（兜住任务静默死亡）
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
                    await _orchestrator.ReconcileEnabledDevicesAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "采集差集巡检异常（下轮继续）");
                }
            }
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

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogWarning("╔════════════════════════════════════════════════════════════════════╗");
        _logger.LogWarning("║          接收到停止信号，开始优雅关闭流程...                        ║");
        _logger.LogWarning("╚════════════════════════════════════════════════════════════════════╝");

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            _logger.LogInformation("【步骤 1/5】停止全部设备采集...");
            await _orchestrator.StopAllAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            _logger.LogInformation("  ✅ 设备采集已停止");

            _logger.LogInformation("【步骤 1.5/5】停止事件触发引擎，归档活跃会话...");
            try
            {
                await _eventTriggerEngine.StopAsync().ConfigureAwait(false);
                _logger.LogInformation("  ✅ 事件触发引擎已停止，所有会话已归档");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "  ⚠️  事件触发引擎停止时发生异常，部分会话可能未正确归档");
            }

            _logger.LogInformation("【步骤 2/5】断开所有机器人连接...");
            _robotManager.DisconnectAll();
            _logger.LogInformation("  ✅ 所有机器人连接已断开");

            _logger.LogInformation("【步骤 3/5】等待 InfluxDB 写入队列清空...");
            try
            {
                await _timeSeriesWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("  ✅ InfluxDB 写入队列已处理（剩余约 {Pending} 批）", _timeSeriesWriter.PendingBatches);
            }
            catch (Exception flushEx)
            {
                _logger.LogWarning(flushEx, "  ⚠️  等待 InfluxDB 队列排空时出现异常");
            }

            _logger.LogInformation("【步骤 4/5】生成最终健康报告...");
            _logger.LogInformation("【步骤 5/5】执行基类清理逻辑...");
            await base.StopAsync(cancellationToken).ConfigureAwait(false);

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
    }
}
