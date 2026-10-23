using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.BigScreenNs;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Produces("application/json")]
    public class BigScreenController : ControllerBase
    {
        private readonly IBigScreenConfigService _screens;
        private readonly IProductionStatService _stats;
        private readonly IBigScreenProductionCycleService _cycles;
        private readonly IBigScreenInspectionService _inspections;
        private readonly IBigScreenActionLogService _logs;
        private readonly IBigScreenWidgetStateService _widgetStates;
        private readonly IBigScreenWidgetValueDailyService _widgetValueDaily;
        private readonly IBigScreenMaintenanceService _maintenance;
        private readonly IBigScreenRecordQueryService _records;

        public BigScreenController(
            IBigScreenConfigService screens,
            IProductionStatService stats,
            IBigScreenProductionCycleService cycles,
            IBigScreenInspectionService inspections,
            IBigScreenActionLogService logs,
            IBigScreenWidgetStateService widgetStates,
            IBigScreenWidgetValueDailyService widgetValueDaily,
            IBigScreenMaintenanceService maintenance,
            IBigScreenRecordQueryService records)
        {
            _screens = screens;
            _stats = stats;
            _cycles = cycles;
            _inspections = inspections;
            _logs = logs;
            _widgetStates = widgetStates;
            _widgetValueDaily = widgetValueDaily;
            _maintenance = maintenance;
            _records = records;
        }

        // ---------- 大屏配置 ----------
        [HttpGet("api/config/big-screens")]
        public async Task<IActionResult> ListScreens([FromQuery] bool? enable, CancellationToken ct)
        {
            var list = await _screens.ListAsync(enable, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapScreen)));
        }

        [HttpGet("api/config/big-screens/{id:long}")]
        public async Task<IActionResult> GetScreen(long id, CancellationToken ct)
        {
            var s = await _screens.GetAsync(id, ct);
            if (s == null) return NotFound(ApiResponse.Fail("大屏不存在", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(MapScreen(s)));
        }

        [HttpGet("api/big-screens/by-code/{code}")]
        public async Task<IActionResult> GetByCode(string code, CancellationToken ct)
        {
            try
            {
                var s = await _screens.GetByCodeAsync(code, requireEnable: true, ct);
                if (s == null) return NotFound(ApiResponse.Fail("大屏不存在或未启用", ErrorCodes.InvalidParameter));
                return Ok(ApiResponse<object>.Ok(MapScreen(s)));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("api/config/big-screens")]
        public async Task<IActionResult> CreateScreen([FromBody] UpsertBigScreenRequest req, CancellationToken ct)
        {
            try
            {
                var s = await _screens.CreateAsync(req ?? new UpsertBigScreenRequest(), ct);
                return Ok(ApiResponse<object>.Ok(MapScreen(s), "已创建"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("api/config/big-screens/{id:long}")]
        public async Task<IActionResult> UpdateScreen(long id, [FromBody] UpsertBigScreenRequest req, CancellationToken ct)
        {
            try
            {
                var s = await _screens.UpdateAsync(id, req ?? new UpsertBigScreenRequest(), ct);
                return Ok(ApiResponse<object>.Ok(MapScreen(s), "已保存"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/config/big-screens/{id:long}")]
        public async Task<IActionResult> DeleteScreen(long id, CancellationToken ct)
        {
            try
            {
                await _screens.DeleteAsync(id, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 产量统计 ----------
        [HttpGet("api/big-screen/production-stats")]
        public async Task<IActionResult> QueryStats(
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromQuery] string? stationCode,
            [FromQuery] string? metricKind,
            [FromQuery] string period = "day",
            [FromQuery] string? productType = null,
            [FromQuery] bool groupByProduct = false,
            CancellationToken ct = default)
        {
            try
            {
                var rows = await _stats.QueryAsync(new ProductionStatQuery
                {
                    From = from,
                    To = to,
                    StationCode = stationCode,
                    MetricKind = metricKind,
                    Period = period,
                    ProductType = productType,
                    GroupByProduct = groupByProduct
                }, ct);
                return Ok(ApiResponse<object>.Ok(rows));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("api/big-screen/production-stats")]
        public async Task<IActionResult> UpsertStat([FromBody] UpsertProductionStatRequest req, CancellationToken ct)
        {
            try
            {
                var row = await _stats.UpsertAsync(req ?? new UpsertProductionStatRequest(), ct);
                return Ok(ApiResponse<object>.Ok(row, "已保存"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("api/big-screen/production-stats/increment")]
        public async Task<IActionResult> IncrementStat([FromBody] IncrementProductionStatRequest req, CancellationToken ct)
        {
            try
            {
                var row = await _stats.IncrementAsync(req ?? new IncrementProductionStatRequest(), ct);
                return Ok(ApiResponse<object>.Ok(row, "已累加"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("api/big-screen/production-stats/rebuild")]
        public async Task<IActionResult> RebuildStats(
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            CancellationToken ct = default)
        {
            try
            {
                var end = (to ?? DateTime.UtcNow).Date;
                var start = (from ?? end.AddDays(-30)).Date;
                var n = await _stats.RebuildFromWorkReportsAsync(start, end, ct);
                return Ok(ApiResponse<object>.Ok(new { upserted = n }, $"已从报工重建 {n} 条日统计"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/big-screen/production-cycles")]
        public async Task<IActionResult> ListProductionCycles(
            [FromQuery] string screenId,
            [FromQuery] string widgetId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromQuery] int limit = 200,
            CancellationToken ct = default)
        {
            try
            {
                var list = await _cycles.ListAsync(screenId, widgetId, from, to, limit, ct);
                return Ok(ApiResponse<object>.Ok(list));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/big-screen/production-cycles/aggregate")]
        public async Task<IActionResult> AggregateProductionCycles(
            [FromQuery] string screenId,
            [FromQuery] string widgetId,
            [FromQuery] DateTime? from = null,
            [FromQuery] DateTime? to = null,
            [FromQuery] string period = "day",
            CancellationToken ct = default)
        {
            try
            {
                var data = await _cycles.AggregateAsync(screenId, widgetId, period, from, to, ct);
                return Ok(ApiResponse<object>.Ok(data));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/big-screen/production-cycles/{id:long}")]
        public async Task<IActionResult> DeleteProductionCycle(
            long id,
            [FromQuery] string? screenId = null,
            [FromQuery] string? widgetId = null,
            [FromQuery] string? metricKind = null,
            CancellationToken ct = default)
        {
            try
            {
                await _cycles.DeleteAsync(id, screenId, widgetId, metricKind, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 点检 ----------
        [HttpGet("api/big-screen/inspections/status")]
        public async Task<IActionResult> InspectionStatus([FromQuery] string checklistId, CancellationToken ct)
        {
            try
            {
                var map = await _inspections.LatestStatusAsync(checklistId, ct);
                return Ok(ApiResponse<object>.Ok(map));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/big-screen/inspections")]
        public async Task<IActionResult> ListInspections(
            [FromQuery] string checklistId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            CancellationToken ct)
        {
            try
            {
                var list = await _inspections.ListAsync(checklistId, from, to, ct);
                return Ok(ApiResponse<object>.Ok(list));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("api/big-screen/inspections/confirm")]
        public async Task<IActionResult> ConfirmInspection([FromBody] ConfirmInspectionRequest req, CancellationToken ct)
        {
            try
            {
                var row = await _inspections.ConfirmAsync(req ?? new ConfirmInspectionRequest(), ct);
                return Ok(ApiResponse<object>.Ok(row, "已确认"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("api/big-screen/inspections/confirm-batch")]
        public async Task<IActionResult> ConfirmInspectionBatch([FromBody] InspectionConfirmBatchRequest req, CancellationToken ct)
        {
            try
            {
                await _inspections.ConfirmBatchAsync(
                    req?.ChecklistId ?? "",
                    req?.ItemIds ?? new List<string>(),
                    req?.OperatorName,
                    ct);
                return Ok(ApiResponse.Ok("已批量确认"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 操作日志 ----------
        [HttpGet("api/big-screen/action-logs")]
        public async Task<IActionResult> ListLogs(
            [FromQuery] string? screenId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromQuery] int limit = 200,
            CancellationToken ct = default)
        {
            var list = await _logs.ListAsync(screenId, from, to, limit, ct);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost("api/big-screen/action-logs")]
        public async Task<IActionResult> AddLog([FromBody] AddActionLogRequest req, CancellationToken ct)
        {
            try
            {
                var row = await _logs.AddAsync(req ?? new AddActionLogRequest(), ct);
                return Ok(ApiResponse<object>.Ok(row));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/big-screen/action-logs")]
        public async Task<IActionResult> ClearLogs([FromQuery] string? screenId, CancellationToken ct)
        {
            await _logs.ClearAsync(screenId, ct);
            return Ok(ApiResponse.Ok("已清空"));
        }

        // ---------- 控件运行时状态（保养计数/计时等） ----------
        [HttpGet("api/big-screen/{screenId}/widget-states/{widgetId}")]
        public async Task<IActionResult> GetWidgetState(string screenId, string widgetId, CancellationToken ct)
        {
            try
            {
                var row = await _widgetStates.GetAsync(screenId, widgetId, ct);
                if (row == null) return Ok(ApiResponse<object>.Ok(null!, "无状态"));
                return Ok(ApiResponse<object>.Ok(MapWidgetState(row)));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("api/big-screen/{screenId}/widget-states/{widgetId}")]
        public async Task<IActionResult> UpsertWidgetState(
            string screenId,
            string widgetId,
            [FromBody] UpsertBigScreenWidgetStateRequest req,
            CancellationToken ct)
        {
            try
            {
                var json = BigScreenWidgetStateService.ResolveStateJson(req ?? new UpsertBigScreenWidgetStateRequest());
                var row = await _widgetStates.UpsertAsync(screenId, widgetId, json, ct);
                return Ok(ApiResponse<object>.Ok(MapWidgetState(row)));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 控件按日最新值（信号数值导出） ----------
        [HttpPost("api/big-screen/widget-value-daily")]
        public async Task<IActionResult> ReportWidgetValueDaily(
            [FromBody] ReportWidgetValueDailyRequest req,
            CancellationToken ct)
        {
            try
            {
                var row = await _widgetValueDaily.UpsertAsync(req ?? new ReportWidgetValueDailyRequest(), ct);
                return Ok(ApiResponse<object>.Ok(MapWidgetValueDaily(row)));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/big-screen/widget-value-daily")]
        public async Task<IActionResult> ListWidgetValueDaily(
            [FromQuery] string screenId,
            [FromQuery] string widgetId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            CancellationToken ct)
        {
            var list = await _widgetValueDaily.ListAsync(screenId, widgetId, from, to, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapWidgetValueDaily)));
        }

        // ---------- 保养记录 ----------
        [HttpGet("api/big-screen/maintenance-records")]
        public async Task<IActionResult> ListMaintenance(
            [FromQuery] string screenId,
            [FromQuery] string? widgetId,
            [FromQuery] string? equipmentKey,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            CancellationToken ct)
        {
            try
            {
                var list = await _maintenance.ListAsync(screenId, widgetId, equipmentKey, from, to, ct);
                return Ok(ApiResponse<object>.Ok(list));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("api/big-screen/maintenance-records")]
        public async Task<IActionResult> AddMaintenance([FromBody] AddMaintenanceRecordRequest req, CancellationToken ct)
        {
            try
            {
                var row = await _maintenance.AddAsync(req ?? new AddMaintenanceRecordRequest(), ct);
                return Ok(ApiResponse<object>.Ok(row, "已记录"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 过程记录（开窗采集） ----------
        [HttpGet("api/big-screen/record-sessions")]
        public async Task<IActionResult> ListRecordSessions(
            [FromQuery] string screenId,
            [FromQuery] string widgetId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromQuery] int limit = 200,
            CancellationToken ct = default)
        {
            try
            {
                var list = await _records.ListSessionsAsync(screenId, widgetId, from, to, limit, ct);
                return Ok(ApiResponse<object>.Ok(list));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/big-screen/record-sessions/{id:long}/samples")]
        public async Task<IActionResult> ListRecordSamples(long id, CancellationToken ct)
        {
            try
            {
                var list = await _records.ListSamplesAsync(id, ct);
                return Ok(ApiResponse<object>.Ok(list));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/big-screen/record-sessions/{id:long}")]
        public async Task<IActionResult> DeleteRecordSession(
            long id,
            [FromQuery] string? screenId = null,
            [FromQuery] string? widgetId = null,
            CancellationToken ct = default)
        {
            try
            {
                await _records.DeleteSessionAsync(id, screenId, widgetId, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/big-screen/record-sample-rows")]
        public async Task<IActionResult> DeleteRecordSampleRow(
            [FromQuery] long sessionId,
            [FromQuery] DateTime sampledAt,
            [FromQuery] int elapsedMs,
            [FromQuery] string? screenId = null,
            [FromQuery] string? widgetId = null,
            CancellationToken ct = default)
        {
            try
            {
                await _records.DeleteSampleMomentAsync(sessionId, sampledAt, elapsedMs, screenId, widgetId, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>过程记录：按采样时刻透视宽表（连续多行 + 条件列解析）</summary>
        [HttpGet("api/big-screen/record-sample-rows")]
        public async Task<IActionResult> ListRecordSampleRows(
            [FromQuery] string screenId,
            [FromQuery] string widgetId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromQuery] int limit = 200,
            CancellationToken ct = default)
        {
            try
            {
                var data = await _records.ListSampleRowsAsync(screenId, widgetId, from, to, limit, ct);
                return Ok(ApiResponse<object>.Ok(data));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/big-screen/record-sessions/compare")]
        public async Task<IActionResult> CompareRecordSessions(
            [FromQuery] string screenId,
            [FromQuery] string widgetId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            [FromQuery] int limit = 8,
            CancellationToken ct = default)
        {
            try
            {
                var data = await _records.CompareAsync(screenId, widgetId, from, to, limit, ct);
                return Ok(ApiResponse<object>.Ok(data));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        private static object MapWidgetValueDaily(Data.Entities.BigScreenWidgetValueDaily s) => new
        {
            id = s.Id,
            screenId = s.ScreenId,
            widgetId = s.WidgetId,
            title = s.Title,
            unit = s.Unit,
            statDate = s.StatDate.ToString("yyyy-MM-dd"),
            numericValue = s.NumericValue,
            textValue = s.TextValue,
            capturedAt = s.CapturedAt
        };

        private static object MapWidgetState(Data.Entities.BigScreenWidgetState s)
        {
            object? state = null;
            try
            {
                state = JsonSerializer.Deserialize<JsonElement>(s.StateJson);
            }
            catch
            {
                state = null;
            }
            return new
            {
                s.Id,
                s.ScreenId,
                s.WidgetId,
                s.StateJson,
                state,
                s.UpdatedAt
            };
        }

        private static object MapScreen(Data.Entities.BigScreen s)
        {
            object? layout = null;
            try
            {
                layout = JsonSerializer.Deserialize<JsonElement>(s.LayoutJson);
            }
            catch
            {
                layout = null;
            }

            return new
            {
                s.Id,
                s.Code,
                s.Name,
                s.Enable,
                s.DesignWidth,
                s.DesignHeight,
                s.Background,
                s.ScaleMode,
                s.LayoutJson,
                layout,
                s.Description,
                s.CreatedAt,
                s.UpdatedAt
            };
        }
    }

    public class InspectionConfirmBatchRequest
    {
        public string ChecklistId { get; set; } = string.Empty;
        public List<string> ItemIds { get; set; } = new();
        public string? OperatorName { get; set; }
    }
}
