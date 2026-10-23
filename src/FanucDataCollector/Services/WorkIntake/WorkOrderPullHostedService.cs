using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using FanucDataCollector.Data;

namespace FanucDataCollector.Services.WorkIntake
{
    /// <summary>轮询 PullApi 工单入口（间隔取自各入口 pullConfig.pollIntervalSeconds）。</summary>
    public class WorkOrderPullHostedService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkOrderPullHostedService> _logger;
        private readonly ConcurrentDictionary<long, DateTime> _lastPullUtc = new();

        public WorkOrderPullHostedService(
            IServiceScopeFactory scopeFactory,
            ILogger<WorkOrderPullHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("【工单入口】Pull 轮询服务已启动");
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await TickAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "【工单入口】Pull 轮询异常");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task TickAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var intake = scope.ServiceProvider.GetRequiredService<IWorkIntakeService>();

            var profiles = await db.WorkIntakeProfiles.AsNoTracking()
                .Where(p => p.Enable && p.ChannelType == "PullApi")
                .ToListAsync(ct);

            var now = DateTime.UtcNow;
            foreach (var profile in profiles)
            {
                var cfg = WorkIntakePullConfigParser.Parse(profile.PullConfigJson);
                if (cfg == null || !cfg.EnablePoll) continue;
                if (string.IsNullOrWhiteSpace(cfg.BaseUrl)) continue;

                var interval = Math.Max(10, cfg.PollIntervalSeconds);
                if (_lastPullUtc.TryGetValue(profile.Id, out var last)
                    && (now - last).TotalSeconds < interval)
                    continue;

                _lastPullUtc[profile.Id] = now;
                try
                {
                    var result = await intake.PullOnceAsync(profile.Id, null, ct);
                    _logger.LogInformation(
                        "【工单入口】定时拉取 Intake={Id} {Msg}",
                        profile.Id, result.Message);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "【工单入口】定时拉取失败 Intake={Id}", profile.Id);
                }
            }
        }
    }
}
