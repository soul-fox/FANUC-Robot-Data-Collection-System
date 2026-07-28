using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/config/work-order-plan-profiles")]
    [Produces("application/json")]
    public class WorkOrderPlanController : ControllerBase
    {
        private readonly IWorkOrderPlanService _plan;
        private readonly ModulesOptions _modules;
        private readonly ILogger<WorkOrderPlanController> _logger;

        public WorkOrderPlanController(
            IWorkOrderPlanService plan,
            IOptions<ModulesOptions> modules,
            ILogger<WorkOrderPlanController> logger)
        {
            _plan = plan;
            _modules = modules.Value;
            _logger = logger;
        }

        private IActionResult? RejectIfDisabled()
        {
            if (_modules.WorkOrder) return null;
            return StatusCode(403, ApiResponse.Fail("工单模块未启用", ErrorCodes.ModuleDisabled));
        }

        [HttpGet]
        public async Task<IActionResult> List(
            [FromQuery] long? lineId,
            [FromQuery] long? stationId,
            [FromQuery] string? kind,
            [FromQuery] bool? enable,
            CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _plan.ListProfilesAsync(lineId, stationId, kind, enable, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapProfile)));
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var p = await _plan.GetProfileAsync(id, ct);
            if (p == null) return NotFound(ApiResponse.Fail("计划规则不存在", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(MapProfile(p)));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] UpsertPlanProfileRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var p = await _plan.CreateProfileAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(MapProfile(p), "计划规则已创建"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpsertPlanProfileRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var p = await _plan.UpdateProfileAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(MapProfile(p), "计划规则已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                await _plan.DeleteProfileAsync(id, ct);
                return Ok(ApiResponse.Ok("计划规则已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("{id:long}/filters")]
        public async Task<IActionResult> CreateFilter(long id, [FromBody] UpsertPlanFilterRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var f = await _plan.UpsertFilterAsync(id, null, req, ct);
                return Ok(ApiResponse<object>.Ok(MapFilter(f), "筛选条件已添加"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}/filters/{filterId:long}")]
        public async Task<IActionResult> UpdateFilter(long id, long filterId, [FromBody] UpsertPlanFilterRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var f = await _plan.UpsertFilterAsync(id, filterId, req, ct);
                return Ok(ApiResponse<object>.Ok(MapFilter(f), "筛选条件已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("filters/{filterId:long}")]
        public async Task<IActionResult> DeleteFilter(long filterId, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                await _plan.DeleteFilterAsync(filterId, ct);
                return Ok(ApiResponse.Ok("筛选条件已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("{id:long}/sort-keys")]
        public async Task<IActionResult> CreateSortKey(long id, [FromBody] UpsertPlanSortKeyRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var s = await _plan.UpsertSortKeyAsync(id, null, req, ct);
                return Ok(ApiResponse<object>.Ok(MapSort(s), "排序键已添加"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}/sort-keys/{sortKeyId:long}")]
        public async Task<IActionResult> UpdateSortKey(long id, long sortKeyId, [FromBody] UpsertPlanSortKeyRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var s = await _plan.UpsertSortKeyAsync(id, sortKeyId, req, ct);
                return Ok(ApiResponse<object>.Ok(MapSort(s), "排序键已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("sort-keys/{sortKeyId:long}")]
        public async Task<IActionResult> DeleteSortKey(long sortKeyId, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                await _plan.DeleteSortKeyAsync(sortKeyId, ct);
                return Ok(ApiResponse.Ok("排序键已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>按产线/工位重算队列筛选与排序</summary>
        [HttpPost("/api/work-orders/recalculate-plan")]
        public async Task<IActionResult> Recalculate(
            [FromQuery] long? lineId,
            [FromQuery] long? stationId,
            CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var result = await _plan.RecalculateAsync(lineId, stationId, ct);
                return Ok(ApiResponse<object>.Ok(result, result.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "重算工单计划失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        [HttpGet("/api/work-orders/resolve-plan-profile")]
        public async Task<IActionResult> ResolveProfile(
            [FromQuery] long? lineId,
            [FromQuery] long? stationId,
            CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var p = await _plan.ResolveProfileAsync(lineId, stationId, ct);
            if (p == null) return Ok(ApiResponse<object?>.Ok(null));
            return Ok(ApiResponse<object>.Ok(MapProfile(p)));
        }

        private static object MapProfile(Data.Entities.WorkOrderPlanProfile p) => new
        {
            p.Id,
            p.Name,
            p.ProfileKind,
            p.ParentProfileId,
            p.ProductionLineId,
            p.StationId,
            p.Priority,
            p.Enable,
            p.Description,
            p.CreatedAt,
            p.UpdatedAt,
            filters = (p.Filters ?? Array.Empty<Data.Entities.WorkOrderPlanFilter>()).Select(MapFilter),
            sortKeys = (p.SortKeys ?? Array.Empty<Data.Entities.WorkOrderPlanSortKey>()).Select(MapSort)
        };

        private static object MapFilter(Data.Entities.WorkOrderPlanFilter f) => new
        {
            f.Id,
            f.ProfileId,
            f.FieldKey,
            f.Operator,
            f.ValueText,
            f.DisplayOrder,
            f.CreatedAt
        };

        private static object MapSort(Data.Entities.WorkOrderPlanSortKey s) => new
        {
            s.Id,
            s.ProfileId,
            s.FieldKey,
            s.Direction,
            s.DisplayOrder,
            s.CreatedAt
        };
    }
}
