using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>
    /// HttpNotifyUpstream 异步发送队列：非 Interlock 时不阻塞事件引擎动作链。
    /// </summary>
    public sealed class HttpNotifyActionQueue : IHostedService, IDisposable
    {
        public const int DefaultCapacity = 256;

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<HttpNotifyActionQueue> _logger;
        private readonly Channel<HttpNotifyJob> _channel;
        private readonly int _capacity;
        private CancellationTokenSource? _cts;
        private Task? _worker;
        private long _enqueued;
        private long _dropped;
        private long _sent;
        private long _failed;

        public HttpNotifyActionQueue(
            IHttpClientFactory httpClientFactory,
            ILogger<HttpNotifyActionQueue> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _capacity = DefaultCapacity;
            _channel = Channel.CreateBounded<HttpNotifyJob>(new BoundedChannelOptions(_capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        }

        public long Enqueued => Interlocked.Read(ref _enqueued);
        public long Dropped => Interlocked.Read(ref _dropped);
        public long PendingApprox => Math.Max(0, Interlocked.Read(ref _enqueued) - Interlocked.Read(ref _sent) - Interlocked.Read(ref _failed) - Interlocked.Read(ref _dropped));

        /// <summary>
        /// 尝试入队；队列满（短超时）返回 false，由调用方按 AlarmOnly 语义记日志即可。
        /// </summary>
        public async Task<bool> TryEnqueueAsync(HttpNotifyJob job, CancellationToken ct = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                await _channel.Writer.WriteAsync(job, linked.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _enqueued);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref _dropped);
                _logger.LogWarning(
                    "HttpNotify 独立队列已满（容量 {Capacity}，累计丢弃 {Dropped}），放弃异步发送 RuleId={RuleId} Url={Url}",
                    _capacity, Interlocked.Read(ref _dropped), job.RuleId, job.Url);
                return false;
            }
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _worker = Task.Run(() => ProcessAsync(_cts.Token), CancellationToken.None);
            _logger.LogInformation("HttpNotifyActionQueue 已启动，容量={Capacity}", _capacity);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _channel.Writer.TryComplete();
            _cts?.Cancel();
            if (_worker != null)
            {
                try
                {
                    await Task.WhenAny(_worker, Task.Delay(3000, cancellationToken)).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // ignore
                }
            }

            _logger.LogInformation(
                "HttpNotifyActionQueue 已停止（Enqueued={Enqueued}, Sent={Sent}, Failed={Failed}, Dropped={Dropped}）",
                Interlocked.Read(ref _enqueued),
                Interlocked.Read(ref _sent),
                Interlocked.Read(ref _failed),
                Interlocked.Read(ref _dropped));
        }

        private async Task ProcessAsync(CancellationToken stoppingToken)
        {
            try
            {
                await foreach (var job in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
                {
                    try
                    {
                        await SendAsync(job, stoppingToken).ConfigureAwait(false);
                        Interlocked.Increment(ref _sent);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref _failed);
                        _logger.LogError(ex,
                            "HttpNotify 异步发送失败 RuleId={RuleId} Device={Device} Url={Url}",
                            job.RuleId, job.DeviceName, job.Url);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // shutdown
            }
        }

        private async Task SendAsync(HttpNotifyJob job, CancellationToken ct)
        {
            var client = _httpClientFactory.CreateClient("WorkIntakePull");
            using var req = new HttpRequestMessage(new HttpMethod(job.Method), job.Url);
            if (!string.IsNullOrWhiteSpace(job.Body)
                && (job.Method is "POST" or "PUT" or "PATCH"))
            {
                req.Content = new StringContent(job.Body, System.Text.Encoding.UTF8, "application/json");
            }

            _logger.LogInformation(
                "【规则动作】HttpNotifyUpstream(异步队列) 发送 RuleId={RuleId} Method={Method} Url={Url} BodyLen={Len}",
                job.RuleId, job.Method, job.Url, job.Body?.Length ?? 0);

            var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            var respBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "【规则动作】HttpNotifyUpstream(异步队列) 上游返回 {Status}: {Body} RuleId={RuleId} Url={Url}",
                    (int)resp.StatusCode, Truncate(respBody, 200), job.RuleId, job.Url);
                return;
            }

            _logger.LogInformation(
                "【规则动作】HttpNotifyUpstream(异步队列) 成功 RuleId={RuleId} Url={Url} Status={Status}",
                job.RuleId, job.Url, (int)resp.StatusCode);
        }

        private static string Truncate(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s[..max] + "…";
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }

    public sealed record HttpNotifyJob(
        long RuleId,
        string? DeviceName,
        string Method,
        string Url,
        string Body);
}
