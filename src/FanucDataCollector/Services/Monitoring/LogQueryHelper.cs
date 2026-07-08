using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FanucDataCollector.Services.Monitoring
{
    /// <summary>
    /// 日志查询辅助工具（用于分析结构化日志）
    /// </summary>
    public static class LogQueryHelper
    {
        /// <summary>
        /// 从 JSON 日志文件中查询特定操作的日志
        /// </summary>
        public static List<LogEntry> QueryByOperationId(string logFilePath, string operationId)
        {
            var results = new List<LogEntry>();

            if (!File.Exists(logFilePath))
                return results;

            foreach (var line in File.ReadLines(logFilePath))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<LogEntry>(line);
                    if (entry?.Properties?.TryGetValue("OperationId", out var opId) == true &&
                        opId?.ToString() == operationId)
                    {
                        results.Add(entry);
                    }
                }
                catch
                {
                    // 跳过解析失败的行
                }
            }

            return results.OrderBy(e => e.Timestamp).ToList();
        }

        /// <summary>
        /// 查询特定设备的所有日志
        /// </summary>
        public static List<LogEntry> QueryByDevice(string logFilePath, string deviceName)
        {
            var results = new List<LogEntry>();

            if (!File.Exists(logFilePath))
                return results;

            foreach (var line in File.ReadLines(logFilePath))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<LogEntry>(line);
                    if (entry?.Properties?.TryGetValue("DeviceName", out var device) == true &&
                        device?.ToString() == deviceName)
                    {
                        results.Add(entry);
                    }
                }
                catch { }
            }

            return results.OrderBy(e => e.Timestamp).ToList();
        }

        /// <summary>
        /// 统计特定事件的发生次数
        /// </summary>
        public static Dictionary<int, int> CountEventsByType(string logFilePath)
        {
            var counts = new Dictionary<int, int>();

            if (!File.Exists(logFilePath))
                return counts;

            foreach (var line in File.ReadLines(logFilePath))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<LogEntry>(line);
                    if (entry?.Properties?.TryGetValue("EventId", out var eventIdObj) == true &&
                        eventIdObj is JsonElement element && element.TryGetInt32(out var eventId))
                    {
                        counts[eventId] = counts.GetValueOrDefault(eventId, 0) + 1;
                    }
                }
                catch { }
            }

            return counts;
        }
    }

    public class LogEntry
    {
        public DateTime Timestamp { get; set; }
        public string Level { get; set; } = string.Empty;
        public string MessageTemplate { get; set; } = string.Empty;
        public string RenderedMessage { get; set; } = string.Empty;
        public Dictionary<string, object>? Properties { get; set; }
        public Exception? Exception { get; set; }
    }
}