namespace FanucDataCollector;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;

    public Worker(ILogger<Worker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Worker 正在运行，当前时间: {time}", DateTimeOffset.Now);

            // TODO: 后面在这里写采集逻辑
            await Task.Delay(2000, stoppingToken); // 每2秒执行一次
        }
    }
}