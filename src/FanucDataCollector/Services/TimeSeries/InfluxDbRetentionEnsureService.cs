using InfluxDB.Client;
using InfluxDB.Client.Api.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.TimeSeries
{
    /// <summary>
    /// 启动时检查 Influx bucket 保留期。
    /// 默认只记日志（RetentionApply=false），避免升级时静默压缩历史数据；
    /// 实施确认后再开 RetentionApply 才真正 UpdateBucket。
    /// </summary>
    public class InfluxDbRetentionEnsureService : IHostedService
    {
        private readonly InfluxDBClient? _client;
        private readonly InfluxDBOptions _options;
        private readonly ILogger<InfluxDbRetentionEnsureService> _logger;

        public InfluxDbRetentionEnsureService(
            ILogger<InfluxDbRetentionEnsureService> logger,
            IOptions<InfluxDBOptions> options,
            InfluxDBClient? client = null)
        {
            _logger = logger;
            _options = options.Value;
            _client = client;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (_client == null)
            {
                _logger.LogDebug("InfluxDBClient 未注入，跳过 bucket 保留期检查");
                return;
            }

            if (_options.RetentionHours <= 0)
            {
                _logger.LogInformation(
                    "InfluxDB RetentionHours≤0，跳过保留期检查（Bucket={Bucket}）",
                    _options.Bucket);
                return;
            }

            var bucketName = (_options.Bucket ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(bucketName))
            {
                _logger.LogWarning("InfluxDB Bucket 未配置，跳过保留期检查");
                return;
            }

            var everySeconds = (long)_options.RetentionHours * 3600L;
            try
            {
                var bucketsApi = _client.GetBucketsApi();
                var bucket = await bucketsApi.FindBucketByNameAsync(bucketName, cancellationToken)
                    .ConfigureAwait(false);

                if (bucket == null)
                {
                    _logger.LogWarning(
                        "未找到 Influx bucket「{Bucket}」，无法检查保留期（请确认 Token/Org/名称）",
                        bucketName);
                    return;
                }

                var current = bucket.RetentionRules?
                    .Select(r => r.EverySeconds)
                    .FirstOrDefault(s => s.HasValue);

                if (current == everySeconds)
                {
                    _logger.LogInformation(
                        "Influx bucket「{Bucket}」保留期已是 {Hours}h（{Seconds}s），无需更新",
                        bucketName, _options.RetentionHours, everySeconds);
                    return;
                }

                if (!_options.RetentionApply)
                {
                    _logger.LogWarning(
                        "Influx bucket「{Bucket}」保留期当前={Prev}，配置目标={Hours}h（{Seconds}s），" +
                        "但 RetentionApply=false，本次不修改（避免静默压缩历史）。" +
                        "实施确认后可在 appsettings 设 InfluxDB:RetentionApply=true",
                        bucketName,
                        FormatRetention(current),
                        _options.RetentionHours,
                        everySeconds);
                    return;
                }

                bucket.RetentionRules ??= new List<BucketRetentionRules>();
                bucket.RetentionRules.Clear();
                bucket.RetentionRules.Add(new BucketRetentionRules(
                    BucketRetentionRules.TypeEnum.Expire,
                    everySeconds));

                await bucketsApi.UpdateBucketAsync(bucket, cancellationToken).ConfigureAwait(false);

                _logger.LogInformation(
                    "已设置 Influx bucket「{Bucket}」保留期：{Prev} → {Hours}h（{Seconds}s）",
                    bucketName,
                    FormatRetention(current),
                    _options.RetentionHours,
                    everySeconds);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "检查/设置 Influx bucket「{Bucket}」保留期失败（采集继续运行；请检查 Token 是否有改 bucket 权限）",
                    bucketName);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private static string FormatRetention(long? everySeconds)
        {
            if (everySeconds is null) return "未设";
            if (everySeconds.Value <= 0) return "无限";
            return $"{everySeconds.Value / 3600.0:0.#}h";
        }
    }
}
