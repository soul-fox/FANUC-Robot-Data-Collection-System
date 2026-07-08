using Serilog.Context;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace FanucDataCollector.Services.Monitoring
{
    /// <summary>
    /// 日志上下文服务（提供结构化日志支持）
    /// </summary>
    public class LogContextService
    {
        private static readonly AsyncLocal<Stack<IDisposable>> _contextStack = new();

        /// <summary>
        /// 创建操作上下文（自动生成 OperationId）
        /// </summary>
        public OperationContext BeginOperation(string operationType, string deviceName, Dictionary<string, object>? additionalProperties = null)
        {
            var operationId = Guid.NewGuid().ToString("N")[..12];  // 取前12位，便于阅读
            return new OperationContext(operationType, operationId, deviceName, additionalProperties);
        }

        /// <summary>
        /// 创建嵌套操作上下文（使用父操作 ID）
        /// </summary>
        public OperationContext BeginNestedOperation(string operationType, string deviceName, string parentOperationId, Dictionary<string, object>? additionalProperties = null)
        {
            var operationId = Guid.NewGuid().ToString("N")[..12];

            var props = additionalProperties ?? new Dictionary<string, object>();
            props["ParentOperationId"] = parentOperationId;

            return new OperationContext(operationType, operationId, deviceName, props);
        }

        /// <summary>
        /// 添加全局上下文属性
        /// </summary>
        public static IDisposable PushProperty(string name, object value)
        {
            var disposable = LogContext.PushProperty(name, value);

            var stack = _contextStack.Value ??= new Stack<IDisposable>();
            stack.Push(disposable);

            return disposable;
        }

        /// <summary>
        /// 批量添加属性
        /// </summary>
        public static IDisposable PushProperties(Dictionary<string, object> properties)
        {
            var disposables = new List<IDisposable>();

            foreach (var kvp in properties)
            {
                disposables.Add(LogContext.PushProperty(kvp.Key, kvp.Value));
            }

            return new CompositeDisposable(disposables);
        }
    }

    /// <summary>
    /// 操作上下文（自动管理日志属性生命周期）
    /// </summary>
    public class OperationContext : IDisposable
    {
        private readonly List<IDisposable> _disposables = new();
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly string _operationType;
        private readonly string _operationId;
        private bool _disposed = false;

        public string OperationId => _operationId;
        public string OperationType => _operationType;
        public long ElapsedMilliseconds => _stopwatch.ElapsedMilliseconds;

        internal OperationContext(string operationType, string operationId, string deviceName, Dictionary<string, object>? additionalProperties = null)
        {
            _operationType = operationType;
            _operationId = operationId;

            // 添加核心属性
            _disposables.Add(LogContext.PushProperty("OperationId", operationId));
            _disposables.Add(LogContext.PushProperty("OperationType", operationType));
            _disposables.Add(LogContext.PushProperty("DeviceName", deviceName));
            _disposables.Add(LogContext.PushProperty("StartTime", DateTime.UtcNow));

            // 添加额外属性
            if (additionalProperties != null)
            {
                foreach (var kvp in additionalProperties)
                {
                    _disposables.Add(LogContext.PushProperty(kvp.Key, kvp.Value));
                }
            }
        }

        /// <summary>
        /// 添加运行时属性
        /// </summary>
        public void AddProperty(string name, object value)
        {
            if (!_disposed)
            {
                _disposables.Add(LogContext.PushProperty(name, value));
            }
        }

        /// <summary>
        /// 标记操作成功
        /// </summary>
        public void Success(Dictionary<string, object>? metrics = null)
        {
            _stopwatch.Stop();
            AddProperty("Status", "Success");
            AddProperty("ElapsedMs", _stopwatch.ElapsedMilliseconds);

            if (metrics != null)
            {
                foreach (var kvp in metrics)
                {
                    AddProperty(kvp.Key, kvp.Value);
                }
            }
        }

        /// <summary>
        /// 标记操作失败
        /// </summary>
        public void Failure(Exception ex, Dictionary<string, object>? metrics = null)
        {
            _stopwatch.Stop();
            AddProperty("Status", "Failed");
            AddProperty("ElapsedMs", _stopwatch.ElapsedMilliseconds);
            AddProperty("ErrorType", ex.GetType().Name);
            AddProperty("ErrorMessage", ex.Message);

            if (metrics != null)
            {
                foreach (var kvp in metrics)
                {
                    AddProperty(kvp.Key, kvp.Value);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;

            _stopwatch.Stop();

            // 反向释放（LIFO）
            for (int i = _disposables.Count - 1; i >= 0; i--)
            {
                _disposables[i]?.Dispose();
            }

            _disposables.Clear();
            _disposed = true;
        }
    }

    /// <summary>
    /// 组合 Disposable（用于批量释放）
    /// </summary>
    internal class CompositeDisposable : IDisposable
    {
        private readonly List<IDisposable> _disposables;

        public CompositeDisposable(List<IDisposable> disposables)
        {
            _disposables = disposables;
        }

        public void Dispose()
        {
            for (int i = _disposables.Count - 1; i >= 0; i--)
            {
                _disposables[i]?.Dispose();
            }
        }
    }

    /// <summary>
    /// 日志事件 ID 常量（便于过滤和统计）
    /// </summary>
    public static class LogEvents
    {
        // 连接相关 (1000-1999)
        public const int ConnectionEstablished = 1001;
        public const int ConnectionLost = 1002;
        public const int ReconnectAttempt = 1003;
        public const int ReconnectSuccess = 1004;
        public const int ReconnectFailed = 1005;

        // 数据采集 (2000-2999)
        public const int CollectionCycleStart = 2001;
        public const int CollectionCycleComplete = 2002;
        public const int SignalReadSuccess = 2003;
        public const int SignalReadFailure = 2004;
        public const int DataValidationFailed = 2005;

        // 数据写入 (3000-3999)
        public const int WriteStart = 3001;
        public const int WriteSuccess = 3002;
        public const int WriteFailure = 3003;
        public const int WriteBatchTooLarge = 3004;

        // 会话管理 (4000-4999)
        public const int SessionStarted = 4001;
        public const int SessionEnded = 4002;
        public const int SessionTimeout = 4003;
        public const int RecordingWindowStarted = 4004;
        public const int RecordingWindowEnded = 4005;

        // 异常和告警 (5000-5999)
        public const int CircuitBreakerTripped = 5001;
        public const int CircuitBreakerReset = 5002;
        public const int CriticalException = 5003;
        public const int HealthCheckFailed = 5004;

        // 系统事件 (9000-9999)
        public const int ServiceStarted = 9001;
        public const int ServiceStopping = 9002;
        public const int ServiceStopped = 9003;
        public const int ConfigurationLoaded = 9004;
    }
}