using Microsoft.Extensions.Logging;

namespace FanucDataCollector.Hosting
{
    /// <summary>
    /// 捕获 Host 在 BackgroundService 未处理异常且 StopHost 时的诊断日志，设置 ExitCode=1，
    /// 以便 Windows 服务 failure 恢复能识别为失败退出。
    /// 正常 Ctrl+C / SCM Stop 不会打这类日志，故不影响干净停机（ExitCode 仍为 0）。
    /// </summary>
    public sealed class BackgroundServiceFaultExitCodeLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new FaultExitCodeLogger(categoryName);

        public void Dispose() { }

        private sealed class FaultExitCodeLogger : ILogger
        {
            private readonly string _category;

            public FaultExitCodeLogger(string category) => _category = category;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel < LogLevel.Error)
                    return;

                // .NET Host 对 BG 故障使用 EventId.Name = BackgroundServiceFaulted / BackgroundServiceStoppingHost
                var name = eventId.Name ?? string.Empty;
                if (name.Contains("BackgroundServiceFaulted", StringComparison.Ordinal)
                    || name.Contains("BackgroundServiceStoppingHost", StringComparison.Ordinal))
                {
                    Environment.ExitCode = 1;
                    return;
                }

                // 兼容仅有消息文本的情况（不同 Hosting 小版本 EventId 可能变化）
                if (!_category.Contains("Microsoft.Extensions.Hosting", StringComparison.Ordinal))
                    return;

                var msg = formatter(state, exception) ?? string.Empty;
                if (msg.Contains("BackgroundService", StringComparison.OrdinalIgnoreCase)
                    && (msg.Contains("StopHost", StringComparison.OrdinalIgnoreCase)
                        || msg.Contains("unhandled exception", StringComparison.OrdinalIgnoreCase)
                        || msg.Contains("未处理", StringComparison.Ordinal)))
                {
                    Environment.ExitCode = 1;
                }
            }
        }
    }
}
