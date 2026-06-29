using FanucDataCollector.Services;

namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IRobotDataCollector _dataCollector;

    public Worker(ILogger<Worker> logger, IRobotDataCollector dataCollector)
    {
        _logger = logger;
        _dataCollector = dataCollector;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Worker 服务已启动");

        try
        {
            // 调用数据采集服务
            await _dataCollector.StartCollectingAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // 服务正常停止时会抛出这个异常，属于正常情况
            _logger.LogInformation("Worker 服务正在停止...");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Worker 服务运行时发生异常");
        }
        finally
        {
            await _dataCollector.StopCollectingAsync();
            _logger.LogInformation("Worker 服务已停止");
        }
    }
}