using FanucDataCollector.Services;

namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IDeviceCollector _deviceCollector;

    public Worker(ILogger<Worker> logger, IDeviceCollector deviceCollector)
    {
        _logger = logger;
        _deviceCollector = deviceCollector;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Worker 服务已启动");

        try
        {
            await _deviceCollector.StartAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Worker 服务正在停止...");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Worker 服务运行时发生异常");
        }
        finally
        {
            await _deviceCollector.StopAsync();
            _logger.LogInformation("Worker 服务已停止");
        }
    }
}