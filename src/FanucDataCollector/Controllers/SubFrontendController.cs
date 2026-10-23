using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.SubFrontendNs;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Produces("application/json")]
    public class SubFrontendController : ControllerBase
    {
        private readonly ISubFrontendService _service;
        private readonly ISubFrontendWidgetStateService _widgetStateService;

        public SubFrontendController(
            ISubFrontendService service,
            ISubFrontendWidgetStateService widgetStateService)
        {
            _service = service;
            _widgetStateService = widgetStateService;
        }

        [HttpGet("api/config/sub-frontends")]
        public async Task<IActionResult> List([FromQuery] bool? enable, CancellationToken ct)
        {
            var list = await _service.ListAsync(enable, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(Map)));
        }

        [HttpGet("api/config/sub-frontends/{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            var p = await _service.GetAsync(id, ct);
            if (p == null) return NotFound(ApiResponse.Fail("子前端不存在", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(Map(p)));
        }

        [HttpPost("api/config/sub-frontends")]
        public async Task<IActionResult> Create([FromBody] UpsertSubFrontendRequest req, CancellationToken ct)
        {
            try
            {
                var p = await _service.CreateAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(Map(p), "已创建"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("api/config/sub-frontends/{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpsertSubFrontendRequest req, CancellationToken ct)
        {
            try
            {
                var p = await _service.UpdateAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(Map(p), "已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/config/sub-frontends/{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            try
            {
                await _service.DeleteAsync(id, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>运行时按 code 取启用布局</summary>
        [HttpGet("api/sub-frontends/by-code/{code}")]
        public async Task<IActionResult> GetByCode(string code, CancellationToken ct)
        {
            var p = await _service.GetByCodeAsync(code, requireEnable: true, ct);
            if (p == null) return NotFound(ApiResponse.Fail("子前端不存在或未启用", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(Map(p)));
        }

        /// <summary>批量拉取某操作台下控件运行时状态</summary>
        [HttpGet("api/sub-frontends/by-code/{code}/widget-states")]
        public async Task<IActionResult> ListWidgetStates(string code, CancellationToken ct)
        {
            try
            {
                var list = await _widgetStateService.ListByConsoleAsync(code, ct);
                return Ok(ApiResponse<object>.Ok(list.Select(MapState)));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("api/sub-frontends/by-code/{code}/widgets/{widgetId}/state")]
        public async Task<IActionResult> GetWidgetState(string code, string widgetId, CancellationToken ct)
        {
            try
            {
                var s = await _widgetStateService.GetAsync(code, widgetId, ct);
                if (s == null) return Ok(ApiResponse<object>.Ok(null!));
                return Ok(ApiResponse<object>.Ok(MapState(s)));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("api/sub-frontends/by-code/{code}/widgets/{widgetId}/state")]
        public async Task<IActionResult> UpsertWidgetState(
            string code,
            string widgetId,
            [FromBody] UpsertWidgetStateRequest req,
            CancellationToken ct)
        {
            try
            {
                var json = SubFrontendWidgetStateService.ResolveStateJson(req ?? new UpsertWidgetStateRequest());
                var s = await _widgetStateService.UpsertAsync(code, widgetId, json, ct);
                return Ok(ApiResponse<object>.Ok(MapState(s), "已保存"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("api/sub-frontends/by-code/{code}/widgets/{widgetId}/state")]
        public async Task<IActionResult> DeleteWidgetState(string code, string widgetId, CancellationToken ct)
        {
            try
            {
                await _widgetStateService.DeleteAsync(code, widgetId, ct);
                return Ok(ApiResponse.Ok("已清除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        private static object Map(Data.Entities.SubFrontend p) => new
        {
            p.Id,
            p.Code,
            p.Name,
            p.Enable,
            p.NavMode,
            p.Description,
            p.LayoutJson,
            layout = TryParse(p.LayoutJson),
            p.CreatedAt,
            p.UpdatedAt
        };

        private static object MapState(Data.Entities.SubFrontendWidgetState s) => new
        {
            s.Id,
            s.ConsoleCode,
            s.WidgetId,
            s.StateJson,
            state = TryParse(s.StateJson),
            s.UpdatedAt
        };

        private static object? TryParse(string json)
        {
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<object>(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
