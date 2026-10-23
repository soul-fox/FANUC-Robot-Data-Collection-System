using FanucDataCollector.Services.Common;
using FanucDataCollector.Services.Lookup;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/config/lookup-tables")]
    [Produces("application/json")]
    public class LookupTableController : ControllerBase
    {
        private readonly ILookupTableService _service;
        private readonly IMySqlAutoIncrementReseedService _reseed;
        private readonly ILogger<LookupTableController> _logger;

        public LookupTableController(
            ILookupTableService service,
            IMySqlAutoIncrementReseedService reseed,
            ILogger<LookupTableController> logger)
        {
            _service = service;
            _reseed = reseed;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool? enable, CancellationToken ct)
        {
            var data = await _service.ListAsync(enable, ct);
            return Ok(new { success = true, data, message = $"共 {data.Count} 张中间表" });
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            var data = await _service.GetAsync(id, ct);
            if (data == null) return NotFound(new { success = false, message = "中间表不存在" });
            return Ok(new { success = true, data });
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] LookupTableCreateRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CreateAsync(req, ct);
                return Ok(new { success = true, data, message = "创建成功" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> UpdateMeta(long id, [FromBody] LookupTableMetaRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.UpdateMetaAsync(id, req, ct);
                return Ok(new { success = true, data, message = "已更新" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            try
            {
                await _service.DeleteAsync(id, ct);
                return Ok(new { success = true, message = "已删除" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:long}/grid")]
        public async Task<IActionResult> SaveGrid(long id, [FromBody] LookupTableGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.SaveGridAsync(id, req, ct);
                return Ok(new { success = true, data, message = "表格已保存" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "保存中间表失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>试跑：用给定属性做唯一匹配（不写上下文）</summary>
        [HttpPost("{id:long}/match")]
        public async Task<IActionResult> Match(long id, [FromBody] Dictionary<string, string>? attributes, CancellationToken ct)
        {
            var data = await _service.MatchUniqueAsync(id, attributes ?? new Dictionary<string, string>(), ct);
            return Ok(new { success = data.Success, data, message = data.Message });
        }

        /// <summary>
        /// 按当前数据重置中间表相关表 AUTO_INCREMENT（空表从 1 起；有数据则为 MAX(id)+1）。
        /// </summary>
        [HttpPost("reset-auto-increment")]
        public async Task<IActionResult> ResetAutoIncrement(CancellationToken ct)
        {
            try
            {
                var data = await _reseed.ReseedAsync(ConfigTableIdentityGroups.LookupTable, ct);
                return Ok(new
                {
                    success = true,
                    data,
                    message = $"已重置 {data.Count} 张中间表相关表的自增序号"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "重置中间表自增序号失败");
                return BadRequest(new { success = false, message = ex.Message });
            }
        }
    }
}
