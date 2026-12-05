using System.Text.Json;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/config/work-order-import-profiles")]
    [Produces("application/json")]
    public class WorkOrderImportProfileController : ControllerBase
    {
        private readonly IWorkOrderImportMappingService _mapping;
        private readonly ModulesOptions _modules;

        public WorkOrderImportProfileController(
            IWorkOrderImportMappingService mapping,
            IOptions<ModulesOptions> modules)
        {
            _mapping = mapping;
            _modules = modules.Value;
        }

        private IActionResult? RejectIfDisabled()
        {
            if (_modules.WorkOrder) return null;
            return StatusCode(403, ApiResponse.Fail("工单模块未启用", ErrorCodes.ModuleDisabled));
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool? enable, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _mapping.ListAsync(enable, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapProfile)));
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var p = await _mapping.GetAsync(id, ct);
            if (p == null) return NotFound(ApiResponse.Fail("配置不存在", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(MapProfile(p)));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] UpsertImportProfileRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var p = await _mapping.CreateAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(MapProfile(p), "导入映射已创建"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpsertImportProfileRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var p = await _mapping.UpdateAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(MapProfile(p), "导入映射已更新"));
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
                await _mapping.DeleteAsync(id, ct);
                return Ok(ApiResponse.Ok("导入映射已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>预览：只映射不落库（自动拆 data/items 多条）</summary>
        [HttpPost("{id:long}/preview")]
        public async Task<IActionResult> Preview(long id, [FromBody] JsonElement payload, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var mapped = await _mapping.MapCustomerPayloadAsync(id, payload, null, ct);
                return Ok(ApiResponse<object>.Ok(new
                {
                    count = mapped.Count,
                    items = mapped
                }, mapped.Count <= 1 ? "映射预览成功" : $"映射预览成功，共 {mapped.Count} 条"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        private static object MapProfile(Data.Entities.WorkOrderImportProfile p)
        {
            List<ImportFieldMapping> mappings;
            try
            {
                mappings = JsonSerializer.Deserialize<List<ImportFieldMapping>>(p.MappingsJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? new List<ImportFieldMapping>();
            }
            catch
            {
                mappings = new List<ImportFieldMapping>();
            }

            return new
            {
                p.Id,
                p.Name,
                p.SourceSystem,
                p.Enable,
                p.Description,
                p.WorkOrderTypeId,
                p.ProductTypeId,
                p.AttributeSource,
                mappings,
                p.ClearUnstartedOnReceive,
                p.CreatedAt,
                p.UpdatedAt
            };
        }
    }
}
