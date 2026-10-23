using System;
using System.Collections.Concurrent;
using System.Linq;
using FanucDataCollector.Exceptions;
using Microsoft.Extensions.Logging;

namespace FanucDataCollector.Services.Monitoring
{
    /// <summary>
    /// 异常处理与恢复策略服务
    /// </summary>
    public class ExceptionHandlingService
    {
        private readonly ILogger<ExceptionHandlingService> _logger;
        private readonly HealthMetricsService _healthMetrics;

        // 记录每个设备每种异常的连续失败次数
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<Type, int>> _consecutiveFailures = new();

        // 熔断器状态（Key = DeviceName）
        private readonly ConcurrentDictionary<string, CircuitBreakerState> _circuitBreakers = new();

        public ExceptionHandlingService(
            ILogger<ExceptionHandlingService> logger,
            HealthMetricsService healthMetrics)
        {
            _logger = logger;
            _healthMetrics = healthMetrics;
        }

        /// <summary>
        /// 处理异常并返回恢复策略
        /// </summary>
        public RecoveryAction HandleException(Exception ex, string deviceName, string context = "")
        {
            // 记录到健康指标
            _healthMetrics.RecordException(deviceName, ex);

            // 转换为分类异常
            var collectorEx = WrapException(ex, deviceName);

            // 增加连续失败计数
            var consecutiveCount = IncrementConsecutiveFailures(deviceName, collectorEx.GetType());

            // 检查熔断器
            if (ShouldTripCircuitBreaker(deviceName, consecutiveCount, collectorEx.Severity))
            {
                _logger.LogError(
                    "【熔断触发】设备 {Device} 因连续 {Count} 次异常触发熔断器，暂停采集 60 秒",
                    deviceName, consecutiveCount);

                TripCircuitBreaker(deviceName, TimeSpan.FromSeconds(60));

                return new RecoveryAction
                {
                    Strategy = RecoveryStrategy.Stop,
                    WaitBeforeRetry = TimeSpan.FromSeconds(60),
                    Message = $"熔断器触发，暂停 60 秒"
                };
            }

            // 根据异常类型决定恢复策略
            var action = DetermineRecoveryAction(collectorEx, consecutiveCount, context);

            // 记录日志
            LogException(collectorEx, action, consecutiveCount, context);

            return action;
        }

        /// <summary>
        /// 成功操作后重置失败计数
        /// </summary>
        public void ResetFailures(string deviceName, Type exceptionType)
        {
            if (_consecutiveFailures.TryGetValue(deviceName, out var failures))
            {
                failures.TryRemove(exceptionType, out _);
            }

            // 重置熔断器
            if (_circuitBreakers.TryGetValue(deviceName, out var breaker) && breaker.IsTripped)
            {
                if (DateTime.UtcNow > breaker.ResetTime)
                {
                    _circuitBreakers.TryRemove(deviceName, out _);
                    _logger.LogInformation("【熔断恢复】设备 {Device} 熔断器已重置", deviceName);
                }
            }
        }

        /// <summary>
        /// 检查熔断器是否处于打开状态。
        /// 到期自动清除时会同步清空该设备失败计数，避免立刻再次熔断。
        /// </summary>
        public bool IsCircuitBreakerTripped(string deviceName)
        {
            if (_circuitBreakers.TryGetValue(deviceName, out var breaker))
            {
                if (breaker.IsTripped && DateTime.UtcNow <= breaker.ResetTime)
                {
                    return true;
                }

                // 超过重置时间，自动清除 + 清空连续失败，给恢复窗口
                if (DateTime.UtcNow > breaker.ResetTime)
                {
                    _circuitBreakers.TryRemove(deviceName, out _);
                    _consecutiveFailures.TryRemove(deviceName, out _);
                    _logger.LogInformation("【熔断恢复】设备 {Device} 熔断器已到期重置，失败计数已清空", deviceName);
                }
            }

            return false;
        }

        /// <summary>
        /// 清除设备全部失败计数与熔断状态（禁用/启用或强制重建连接时调用）
        /// </summary>
        public void ClearDeviceState(string deviceName)
        {
            _consecutiveFailures.TryRemove(deviceName, out _);
            _circuitBreakers.TryRemove(deviceName, out _);
            _logger.LogInformation("【状态清除】设备 {Device} 熔断与失败计数已清空", deviceName);
        }

        // ==================== 私有方法 ====================

        /// <summary>
        /// 将普通异常包装为分类异常
        /// </summary>
        private CollectorException WrapException(Exception ex, string deviceName)
        {
            if (ex is CollectorException collectorEx)
            {
                return collectorEx;
            }

            // 根据异常类型和消息推断分类
            var message = ex.Message.ToLower();

            if (message.Contains("connection") || message.Contains("连接"))
            {
                return new ConnectionException($"设备 {deviceName} 连接异常", ex)
                {
                    DeviceName = deviceName
                };
            }

            if (message.Contains("timeout") || message.Contains("超时"))
            {
                return new ConnectionTimeoutException(deviceName, 5000);
            }

            if (message.Contains("influxdb") || message.Contains("写入"))
            {
                return new WriteException($"设备 {deviceName} 写入异常", ex)
                {
                    DeviceName = deviceName
                };
            }

            // 默认为读取异常
            return new ReadException($"设备 {deviceName} 发生异常", ex)
            {
                DeviceName = deviceName
            };
        }

        /// <summary>
        /// 增加连续失败计数
        /// </summary>
        private int IncrementConsecutiveFailures(string deviceName, Type exceptionType)
        {
            var failures = _consecutiveFailures.GetOrAdd(deviceName, _ => new ConcurrentDictionary<Type, int>());
            return failures.AddOrUpdate(exceptionType, 1, (_, count) => count + 1);
        }

        /// <summary>
        /// 判断是否应该触发熔断器
        /// </summary>
        private bool ShouldTripCircuitBreaker(string deviceName, int consecutiveCount, ExceptionSeverity severity)
        {
            // 已经触发的不再重复触发
            if (IsCircuitBreakerTripped(deviceName))
            {
                return false;
            }

            // 根据严重程度设置不同的阈值
            var threshold = severity switch
            {
                ExceptionSeverity.Critical => 3,
                ExceptionSeverity.High => 10,
                ExceptionSeverity.Medium => 20,
                _ => 50
            };

            return consecutiveCount >= threshold;
        }

        /// <summary>
        /// 触发熔断器
        /// </summary>
        private void TripCircuitBreaker(string deviceName, TimeSpan duration)
        {
            _circuitBreakers[deviceName] = new CircuitBreakerState
            {
                IsTripped = true,
                TrippedAt = DateTime.UtcNow,
                ResetTime = DateTime.UtcNow.Add(duration)
            };
        }

        /// <summary>
        /// 决定恢复策略
        /// </summary>
        private RecoveryAction DetermineRecoveryAction(CollectorException ex, int consecutiveCount, string context)
        {
            var action = new RecoveryAction
            {
                Strategy = ex.SuggestedRecovery,
                Severity = ex.Severity
            };

            switch (ex)
            {
                // ==================== 连接异常 ====================
                case ConnectionLostException:
                    action.Strategy = RecoveryStrategy.Retry;
                    action.WaitBeforeRetry = CalculateBackoff(consecutiveCount, baseSeconds: 2, maxSeconds: 60);
                    action.Message = $"连接中断，等待 {action.WaitBeforeRetry.TotalSeconds:F0}s 后重连";
                    break;

                case InitialConnectionFailedException:
                    action.Strategy = RecoveryStrategy.Retry;
                    action.WaitBeforeRetry = CalculateBackoff(consecutiveCount, baseSeconds: 5, maxSeconds: 120);
                    action.Message = $"初始连接失败，等待 {action.WaitBeforeRetry.TotalSeconds:F0}s 后重试";
                    break;

                case ConnectionTimeoutException:
                    action.Strategy = RecoveryStrategy.Retry;
                    action.WaitBeforeRetry = TimeSpan.FromSeconds(3);
                    action.Message = "连接超时，3秒后重试";
                    break;

                // ==================== 读取异常 ====================
                case SignalReadFailedException readEx when readEx.ConsecutiveFailures > 10:
                    action.Strategy = RecoveryStrategy.Degrade;
                    action.Message = $"信号 {readEx.SignalName} 连续失败 {readEx.ConsecutiveFailures} 次，跳过该信号";
                    break;

                case SignalReadFailedException:
                    action.Strategy = RecoveryStrategy.Ignore;
                    action.Message = "单次读取失败，继续";
                    break;

                case DataValidationException:
                    action.Strategy = RecoveryStrategy.Ignore;
                    action.Message = "数据校验失败，标记为脏数据";
                    break;

                // ==================== 写入异常 ====================
                case InfluxDbUnreachableException influxEx when influxEx.ConsecutiveFailures > 5:
                    action.Strategy = RecoveryStrategy.Degrade;
                    action.WaitBeforeRetry = TimeSpan.FromSeconds(10);
                    action.Message = $"InfluxDB 持续不可达，降低写入频率";
                    break;

                case InfluxDbUnreachableException:
                    action.Strategy = RecoveryStrategy.Retry;
                    action.WaitBeforeRetry = CalculateBackoff(consecutiveCount, baseSeconds: 1, maxSeconds: 16);
                    action.Message = $"InfluxDB 写入失败，{action.WaitBeforeRetry.TotalSeconds:F0}s 后重试";
                    break;

                case BatchTooLargeException batchEx:
                    action.Strategy = RecoveryStrategy.Degrade;
                    action.Message = $"减小批次从 {batchEx.BatchSize} 到 {batchEx.RecommendedSize}";
                    action.AdditionalData["NewBatchSize"] = batchEx.RecommendedSize;
                    break;

                // ==================== 数据库异常 ====================
                case DatabasePoolExhaustedException:
                    action.Strategy = RecoveryStrategy.Degrade;
                    action.WaitBeforeRetry = TimeSpan.FromSeconds(5);
                    action.Message = "数据库连接池耗尽，等待 5s";
                    break;

                // ==================== 业务异常 ====================
                case ConfigurationException:
                    action.Strategy = RecoveryStrategy.Stop;
                    action.Message = "配置错误，停止采集";
                    break;
            }

            return action;
        }

        /// <summary>
        /// 计算指数退避时间
        /// </summary>
        private TimeSpan CalculateBackoff(int attempt, int baseSeconds, int maxSeconds)
        {
            var seconds = Math.Min(baseSeconds * Math.Pow(2, attempt - 1), maxSeconds);
            return TimeSpan.FromSeconds(seconds);
        }

        /// <summary>
        /// 记录异常日志
        /// </summary>
        private void LogException(CollectorException ex, RecoveryAction action, int consecutiveCount, string context)
        {
            var contextInfo = string.IsNullOrEmpty(context) ? "" : $" [{context}]";
            var consecutiveInfo = consecutiveCount > 1 ? $"（连续第 {consecutiveCount} 次）" : "";

            var logMessage = $"【异常处理】{ex.DeviceName}{contextInfo} {ex.Message} {consecutiveInfo} → {action.Message}";

            switch (ex.Severity)
            {
                case ExceptionSeverity.Critical:
                    _logger.LogCritical(ex, logMessage);
                    break;
                case ExceptionSeverity.High:
                    _logger.LogError(ex, logMessage);
                    break;
                case ExceptionSeverity.Medium:
                    _logger.LogWarning(logMessage);
                    break;
                case ExceptionSeverity.Low:
                case ExceptionSeverity.Trivial:
                    _logger.LogInformation(logMessage);
                    break;
            }
        }
    }

    // ==================== 辅助类 ====================

    /// <summary>
    /// 恢复动作
    /// </summary>
    public class RecoveryAction
    {
        public RecoveryStrategy Strategy { get; set; }
        public ExceptionSeverity Severity { get; set; }
        public TimeSpan WaitBeforeRetry { get; set; } = TimeSpan.Zero;
        public string Message { get; set; } = string.Empty;
        public Dictionary<string, object> AdditionalData { get; set; } = new();
    }

    /// <summary>
    /// 熔断器状态
    /// </summary>
    public class CircuitBreakerState
    {
        public bool IsTripped { get; set; }
        public DateTime TrippedAt { get; set; }
        public DateTime ResetTime { get; set; }
    }
}