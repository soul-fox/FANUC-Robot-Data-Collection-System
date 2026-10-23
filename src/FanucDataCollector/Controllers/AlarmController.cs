using FanucDataCollector.Services.Monitoring;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 报警查询 / 确认 / 统计 API（对接前端报警管理页）
    /// </summary>
    [ApiController]
    [Route("api/alarms")]
    [Produces("application/json")]
    public class AlarmController : ControllerBase
    {
        private readonly AlarmService _alarmService;
        private readonly ILogger<AlarmController> _logger;

        public AlarmController(AlarmService alarmService, ILogger<AlarmController> logger)
        {
            _alarmService = alarmService;
            _logger = logger;
        }

        /// <summary>
        /// 实时报警（最近 N 条，优先未确认）
        /// </summary>
        [HttpGet("realtime")]
        public async Task<IActionResult> GetRealtime([FromQuery] int limit = 50)
        {
            try
            {
                var data = await _alarmService.GetRealtimeAlarmsAsync(limit);
                return Ok(new { success = true, data, message = "实时报警获取成功" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取实时报警失败");
                return StatusCode(500, new { success = false, message = "获取实时报警失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 历史报警查询
        /// </summary>
        [HttpGet("history")]
        public async Task<IActionResult> GetHistory(
            [FromQuery] DateTime? startTime = null,
            [FromQuery] DateTime? endTime = null,
            [FromQuery] string? deviceName = null,
            [FromQuery] string? severity = null,
            [FromQuery] int limit = 200,
            [FromQuery] int offset = 0)
        {
            try
            {
                var data = await _alarmService.QueryAlarmsAsync(
                    startTime, endTime, deviceName, severity, limit, offset);
                return Ok(new { success = true, data, message = "历史报警获取成功" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取历史报警失败");
                return StatusCode(500, new { success = false, message = "获取历史报警失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 确认单条报警
        /// </summary>
        [HttpPost("{id:long}/confirm")]
        public async Task<IActionResult> Confirm(long id)
        {
            try
            {
                var ok = await _alarmService.ConfirmAlarmAsync(id);
                if (!ok)
                    return NotFound(new { success = false, message = $"报警 ID {id} 不存在" });

                return Ok(new { success = true, message = "报警已确认" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "确认报警失败, Id={Id}", id);
                return StatusCode(500, new { success = false, message = "确认报警失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 批量确认报警
        /// </summary>
        [HttpPost("confirm-batch")]
        public async Task<IActionResult> ConfirmBatch([FromBody] ConfirmBatchRequest request)
        {
            try
            {
                var ids = request?.Ids ?? new List<long>();
                var count = await _alarmService.ConfirmAlarmsBatchAsync(ids);
                return Ok(new { success = true, data = new { confirmed = count }, message = $"已确认 {count} 条报警" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "批量确认报警失败");
                return StatusCode(500, new { success = false, message = "批量确认失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 报警统计（按严重程度）
        /// </summary>
        [HttpGet("statistics")]
        public async Task<IActionResult> GetStatistics(
            [FromQuery] DateTime? startTime = null,
            [FromQuery] DateTime? endTime = null,
            [FromQuery] string? deviceName = null)
        {
            try
            {
                var data = await _alarmService.GetAlarmStatisticsAsync(startTime, endTime, deviceName);
                return Ok(new { success = true, data, message = "报警统计获取成功" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取报警统计失败");
                return StatusCode(500, new { success = false, message = "获取报警统计失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 报警趋势（按时间桶聚合）
        /// </summary>
        [HttpGet("trend")]
        public async Task<IActionResult> GetTrend(
            [FromQuery] DateTime? startTime = null,
            [FromQuery] DateTime? endTime = null,
            [FromQuery] string interval = "1h")
        {
            try
            {
                var data = await _alarmService.GetAlarmTrendAsync(startTime, endTime, interval);
                return Ok(new { success = true, data, message = "报警趋势获取成功" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取报警趋势失败");
                return StatusCode(500, new { success = false, message = "获取报警趋势失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 单条报警前后信号趋势（默认 ±10 分钟）
        /// </summary>
        [HttpGet("{id:long}/signal-trend")]
        public async Task<IActionResult> GetSignalTrend(
            long id,
            [FromQuery] int minutesBefore = 10,
            [FromQuery] int minutesAfter = 10)
        {
            try
            {
                var data = await _alarmService.GetAlarmSignalTrendAsync(id, minutesBefore, minutesAfter);
                return Ok(new { success = true, data, message = data.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取报警信号趋势失败, Id={Id}", id);
                return StatusCode(500, new { success = false, message = "获取报警信号趋势失败：" + ex.Message });
            }
        }

        /// <summary>
        /// 导出报警（CSV，主后台/大屏共用）
        /// </summary>
        [HttpGet("export")]
        public async Task<IActionResult> Export(
            [FromQuery] string scope = "realtime",
            [FromQuery] DateTime? startTime = null,
            [FromQuery] DateTime? endTime = null,
            [FromQuery] string? deviceName = null,
            [FromQuery] string? severity = null,
            [FromQuery] int limit = 2000)
        {
            try
            {
                List<Services.Monitoring.AlarmApiDto> data;
                if (string.Equals(scope, "history", StringComparison.OrdinalIgnoreCase))
                {
                    data = await _alarmService.QueryAlarmsAsync(
                        startTime, endTime, deviceName, severity, Math.Clamp(limit, 1, 5000), 0);
                }
                else
                {
                    data = await _alarmService.GetRealtimeAlarmsAsync(Math.Clamp(limit, 1, 500));
                }

                var sb = new System.Text.StringBuilder();
                sb.Append('\uFEFF');
                sb.AppendLine("时间,设备,等级,信号,内容,已确认");
                foreach (var a in data)
                {
                    sb.AppendLine(string.Join(",",
                        Csv(a.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                        Csv(a.DeviceName),
                        Csv(a.Severity),
                        Csv(a.SignalName),
                        Csv(a.Message),
                        Csv(a.IsConfirmed ? "是" : "否")));
                }

                var bytes = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
                var name = $"alarms_{scope}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
                return File(bytes, "text/csv; charset=utf-8", name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "导出报警失败");
                return StatusCode(500, new { success = false, message = "导出报警失败：" + ex.Message });
            }
        }

        private static string Csv(string? value)
        {
            var s = value ?? "";
            if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
                return $"\"{s.Replace("\"", "\"\"")}\"";
            return s;
        }
    }

    public class ConfirmBatchRequest
    {
        public List<long> Ids { get; set; } = new();
    }
}
