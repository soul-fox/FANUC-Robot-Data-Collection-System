using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FanucDataCollector.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FanucDataCollector.Services.Monitoring
{
    /// <summary>
    /// 健康指标收集与输出服务（单例）
    /// </summary>
    public class HealthMetricsService : BackgroundService
    {
        private readonly ILogger<HealthMetricsService> _logger;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hubContext;
        private readonly ConcurrentDictionary<string, DeviceHealthMetrics> _deviceMetrics = new();
        private readonly SystemHealthMetrics _systemMetrics = new();
        private readonly DateTime _startTime = DateTime.UtcNow;
        private readonly Process _currentProcess = Process.GetCurrentProcess();

        // 性能计数器（用于 CPU 监控）
        private DateTime _lastCpuCheck = DateTime.MinValue;
        private TimeSpan _lastTotalProcessorTime = TimeSpan.Zero;

        public HealthMetricsService(
            ILogger<HealthMetricsService> logger,
            IHubContext<DataCollectionHub, IDataCollectionClient> hubContext)
        {
            _logger = logger;
            _hubContext = hubContext;
            _systemMetrics.StartTime = _startTime;
        }

        // ==================== 设备指标记录方法 ====================

        /// <summary>
        /// 获取或创建设备指标
        /// </summary>
        public DeviceHealthMetrics GetOrCreateDeviceMetrics(string deviceName)
        {
            return _deviceMetrics.GetOrAdd(deviceName, _ => new DeviceHealthMetrics
            {
                DeviceName = deviceName
            });
        }

        /// <summary>
        /// 记录连接状态变化，并推送到前端 SignalR。
        /// </summary>
        public void RecordConnectionStateChange(
            string deviceName,
            bool isConnected,
            string? deviceType = null,
            string? reason = null)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            var previous = metrics.IsConnected;
            var changed = previous != isConnected;

            if (isConnected && !previous)
            {
                metrics.LastConnectedTime = DateTime.UtcNow;
                // 仅在曾断开过之后再计为「重连成功」，避免首次连接也 +1
                if (metrics.LastDisconnectedTime.HasValue)
                    metrics.IncrementSuccessfulReconnects();
                _logger.LogInformation("【连接状态变化】{Device} → 已连接 ({Reason})", deviceName, reason ?? "-");
            }
            else if (!isConnected && previous)
            {
                metrics.LastDisconnectedTime = DateTime.UtcNow;
                _logger.LogWarning("【连接状态变化】{Device} → 已断开 ({Reason})", deviceName, reason ?? "-");
            }

            metrics.IsConnected = isConnected;

            if (changed || !string.IsNullOrEmpty(reason))
            {
                _ = PushConnectionStatusAsync(deviceName, isConnected, deviceType, reason);
            }
        }

        private async Task PushConnectionStatusAsync(
            string deviceName,
            bool isConnected,
            string? deviceType,
            string? reason)
        {
            try
            {
                var dto = new DeviceConnectionStatusDto
                {
                    DeviceName = deviceName,
                    DeviceType = deviceType ?? string.Empty,
                    IsConnected = isConnected,
                    Timestamp = DateTime.UtcNow,
                    Reason = reason
                };

                // 设备组 + 全体：兼容未订阅分组的页面
                await _hubContext.Clients.Group(DataCollectionHub.GetDeviceGroupName(deviceName))
                    .ReceiveConnectionStatus(dto);
                await _hubContext.Clients.All.ReceiveConnectionStatus(dto);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "推送设备连接状态失败 → {Device}", deviceName);
            }
        }

        /// <summary>
        /// 记录重连尝试
        /// </summary>
        public void RecordReconnectAttempt(string deviceName)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            metrics.IncrementReconnectAttempts();
        }

        /// <summary>
        /// 记录采集周期
        /// </summary>
        public void RecordCollectionCycle(string deviceName, int pointsCollected, double elapsedMs)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            metrics.IncrementCollectionCycles();
            metrics.AddPointsCollected(pointsCollected);

            // 计算滑动平均（简化版）
            metrics.AverageCollectionTimeMs =
                (metrics.AverageCollectionTimeMs * 0.9) + (elapsedMs * 0.1);
        }

        /// <summary>
        /// 记录写入成功
        /// </summary>
        public void RecordWriteSuccess(string deviceName, int pointsWritten, double elapsedMs)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            metrics.AddPointsWritten(pointsWritten);

            metrics.AverageWriteTimeMs =
                (metrics.AverageWriteTimeMs * 0.9) + (elapsedMs * 0.1);
        }

        /// <summary>
        /// 记录写入失败
        /// </summary>
        public void RecordWriteFailure(string deviceName, int pointsLost)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            metrics.IncrementWriteFailures();
            if (pointsLost > 0)
                metrics.AddPointsWriteFailed(pointsLost);
        }

        /// <summary>
        /// 记录异常
        /// </summary>
        public void RecordException(string deviceName, Exception ex)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            metrics.IncrementExceptions();
            metrics.LastExceptionTime = DateTime.UtcNow;
            metrics.LastExceptionMessage = ex.Message;
        }

        /// <summary>
        /// 更新会话统计
        /// </summary>
        public void UpdateSessionStats(string deviceName, int activeSessions, int activeWindows)
        {
            var metrics = GetOrCreateDeviceMetrics(deviceName);
            metrics.ActiveSessionsCount = activeSessions;
            metrics.ActiveRecordingWindowsCount = activeWindows;
        }

        // ==================== 对外查询（供 HealthController 使用） ====================

        /// <summary>
        /// 获取当前系统健康指标（先刷新再返回快照）
        /// </summary>
        public SystemHealthSnapshot GetCurrentSystemMetrics()
        {
            CollectSystemMetrics();

            return new SystemHealthSnapshot
            {
                WorkingSetMemoryMB = _systemMetrics.WorkingSetMemoryMB,
                PrivateMemoryMB = _systemMetrics.PrivateMemoryMB,
                CpuUsagePercent = Math.Round(_systemMetrics.CpuUsagePercent, 2),
                ThreadCount = _systemMetrics.ThreadCount,
                HandleCount = _systemMetrics.HandleCount,
                // 前端按秒数解析
                Uptime = Math.Round(_systemMetrics.Uptime.TotalSeconds, 0),
                StartTime = _systemMetrics.StartTime,
                Gen0Collections = _systemMetrics.Gen0Collections,
                Gen1Collections = _systemMetrics.Gen1Collections,
                Gen2Collections = _systemMetrics.Gen2Collections,
                TotalMemoryMB = _systemMetrics.TotalMemoryMB
            };
        }

        /// <summary>
        /// 获取全部设备健康指标
        /// </summary>
        public List<DeviceHealthMetrics> GetAllDeviceMetrics()
        {
            return _deviceMetrics.Values
                .OrderBy(m => m.DeviceName)
                .ToList();
        }

        /// <summary>
        /// 获取单个设备健康指标（不存在返回 null）
        /// </summary>
        public DeviceHealthMetrics? GetDeviceMetrics(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return null;

            return _deviceMetrics.TryGetValue(deviceName, out var metrics) ? metrics : null;
        }

        // ==================== 系统指标收集 ====================

        /// <summary>
        /// 收集系统级指标
        /// </summary>
        private void CollectSystemMetrics()
        {
            try
            {
                _currentProcess.Refresh();

                // 内存指标
                _systemMetrics.WorkingSetMemoryMB = _currentProcess.WorkingSet64 / 1024 / 1024;
                _systemMetrics.PrivateMemoryMB = _currentProcess.PrivateMemorySize64 / 1024 / 1024;
                _systemMetrics.TotalMemoryMB = GC.GetTotalMemory(false) / 1024 / 1024;

                // 线程和句柄
                _systemMetrics.ThreadCount = _currentProcess.Threads.Count;
                _systemMetrics.HandleCount = _currentProcess.HandleCount;

                // GC 信息
                _systemMetrics.Gen0Collections = GC.CollectionCount(0);
                _systemMetrics.Gen1Collections = GC.CollectionCount(1);
                _systemMetrics.Gen2Collections = GC.CollectionCount(2);

                // 运行时间
                _systemMetrics.Uptime = DateTime.UtcNow - _startTime;

                // CPU 使用率（简化计算）
                var currentTime = DateTime.UtcNow;
                var currentTotalProcessorTime = _currentProcess.TotalProcessorTime;

                if (_lastCpuCheck != DateTime.MinValue)
                {
                    var cpuUsedMs = (currentTotalProcessorTime - _lastTotalProcessorTime).TotalMilliseconds;
                    var totalMsPassed = (currentTime - _lastCpuCheck).TotalMilliseconds;
                    var cpuUsageTotal = cpuUsedMs / (Environment.ProcessorCount * totalMsPassed);

                    _systemMetrics.CpuUsagePercent = cpuUsageTotal * 100;
                }

                _lastCpuCheck = currentTime;
                _lastTotalProcessorTime = currentTotalProcessorTime;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "收集系统指标时发生异常");
            }
        }

        // ==================== 健康报告输出 ====================

        /// <summary>
        /// 生成并输出健康报告
        /// </summary>
        private void OutputHealthReport()
        {
            CollectSystemMetrics();

            var report = new StringBuilder();
            report.AppendLine("╔════════════════════════════════════════════════════════════════════╗");
            report.AppendLine("║                    📊 系统健康检查报告                              ║");
            report.AppendLine("╠════════════════════════════════════════════════════════════════════╣");

            // ==================== 系统指标 ====================
            report.AppendLine("║ 🖥️  系统资源                                                        ║");
            report.AppendLine($"║   运行时长: {FormatUptime(_systemMetrics.Uptime)}");
            report.AppendLine($"║   内存使用: 工作集 {_systemMetrics.WorkingSetMemoryMB} MB | 私有 {_systemMetrics.PrivateMemoryMB} MB | GC {_systemMetrics.TotalMemoryMB} MB");
            report.AppendLine($"║   CPU 使用率: {_systemMetrics.CpuUsagePercent:F1}%");
            report.AppendLine($"║   线程数: {_systemMetrics.ThreadCount} | 句柄数: {_systemMetrics.HandleCount}");
            report.AppendLine($"║   GC 收集: Gen0={_systemMetrics.Gen0Collections} | Gen1={_systemMetrics.Gen1Collections} | Gen2={_systemMetrics.Gen2Collections}");
            report.AppendLine("╠════════════════════════════════════════════════════════════════════╣");

            // ==================== 设备指标 ====================
            if (_deviceMetrics.Any())
            {
                foreach (var kvp in _deviceMetrics.OrderBy(x => x.Key))
                {
                    var device = kvp.Key;
                    var metrics = kvp.Value;

                    string statusIcon = metrics.IsConnected ? "✅" : "❌";
                    string statusText = metrics.IsConnected ? "已连接" : "已断开";

                    report.AppendLine($"║ {statusIcon} {device} ({statusText})");
                    report.AppendLine($"║   采集: 周期数={metrics.TotalCollectionCycles} | 总点数={metrics.TotalPointsCollected:N0} | 平均耗时={metrics.AverageCollectionTimeMs:F1}ms");
                    var writeRateText = metrics.WriteSuccessRate.HasValue
                        ? $"{metrics.WriteSuccessRate.Value:F2}%"
                        : "N/A";
                    report.AppendLine($"║   写入: 成功={metrics.TotalPointsWritten:N0} | 失败点={metrics.TotalPointsWriteFailed:N0} | 失败批={metrics.TotalWriteFailures} | 成功率={writeRateText} | 平均写耗时={metrics.AverageWriteTimeMs:F1}ms");
                    report.AppendLine($"║   连接: 重连尝试={metrics.TotalReconnectAttempts} | 成功={metrics.SuccessfulReconnects}");
                    report.AppendLine($"║   异常: 总数={metrics.TotalExceptions} | 最近={FormatDateTime(metrics.LastExceptionTime)}");

                    if (!string.IsNullOrEmpty(metrics.LastExceptionMessage))
                    {
                        report.AppendLine($"║         └─ {TruncateString(metrics.LastExceptionMessage, 50)}");
                    }

                    report.AppendLine($"║   会话: 活跃={metrics.ActiveSessionsCount} | 录制窗口={metrics.ActiveRecordingWindowsCount}");

                    // 健康度评分
                    string healthStatus = EvaluateDeviceHealth(metrics);
                    report.AppendLine($"║   健康度: {healthStatus}");
                    report.AppendLine("╠════════════════════════════════════════════════════════════════════╣");
                }
            }
            else
            {
                report.AppendLine("║ ⚠️  暂无设备数据                                                    ║");
                report.AppendLine("╠════════════════════════════════════════════════════════════════════╣");
            }

            report.AppendLine("╚════════════════════════════════════════════════════════════════════╝");

            _logger.LogInformation(report.ToString());
        }

        /// <summary>
        /// 评估设备健康度
        /// </summary>
        private string EvaluateDeviceHealth(DeviceHealthMetrics metrics)
        {
            if (!metrics.IsConnected)
                return "🔴 离线";

            if (!metrics.WriteSuccessRate.HasValue)
                return "🟢 良好 (尚无写入统计)";

            if (metrics.WriteSuccessRate.Value < 90)
                return "🟠 警告 (写入成功率低)";

            if (metrics.TotalExceptions > 10 && metrics.LastExceptionTime.HasValue &&
                (DateTime.UtcNow - metrics.LastExceptionTime.Value).TotalMinutes < 5)
                return "🟠 警告 (频繁异常)";

            if (metrics.WriteSuccessRate.Value >= 99.9)
                return "🟢 优秀";

            return "🟢 良好";
        }

        // ==================== 后台任务 ====================

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("HealthMetricsService 已启动，每 30 秒输出一次健康报告");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                    OutputHealthReport();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "健康检查服务执行异常");
                }
            }

            _logger.LogInformation("HealthMetricsService 已停止");
        }

        // ==================== 辅助方法 ====================

        private static string FormatUptime(TimeSpan uptime)
        {
            if (uptime.TotalDays >= 1)
                return $"{uptime.Days}天 {uptime.Hours}小时 {uptime.Minutes}分钟";
            if (uptime.TotalHours >= 1)
                return $"{uptime.Hours}小时 {uptime.Minutes}分钟";
            return $"{uptime.Minutes}分钟 {uptime.Seconds}秒";
        }

        private static string FormatDateTime(DateTime? dt)
        {
            if (!dt.HasValue) return "无";

            var elapsed = DateTime.UtcNow - dt.Value;
            if (elapsed.TotalSeconds < 60)
                return $"{elapsed.TotalSeconds:F0}秒前";
            if (elapsed.TotalMinutes < 60)
                return $"{elapsed.TotalMinutes:F0}分钟前";
            if (elapsed.TotalHours < 24)
                return $"{elapsed.TotalHours:F0}小时前";

            return $"{elapsed.TotalDays:F0}天前";
        }

        private static string TruncateString(string str, int maxLength)
        {
            if (string.IsNullOrEmpty(str) || str.Length <= maxLength)
                return str;

            return str.Substring(0, maxLength - 3) + "...";
        }


        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("HealthMetricsService 正在停止...");
            _logger.LogInformation("生成最终健康报告：");
            OutputHealthReport();
            await base.StopAsync(cancellationToken);
            _logger.LogInformation("HealthMetricsService 已停止");
        }
    }
}