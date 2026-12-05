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
        public async Task<IActionResult> Get(long id, [FromQuery] bool includeRows = false, CancellationToken ct = default)
        {
            var data = await _service.GetAsync(id, includeRows, ct);
            if (data == null) return NotFound(new { success = false, message = "中间表不存在" });
            return Ok(new { success = true, data });
        }

        [HttpGet("{id:long}/rows")]
        public async Task<IActionResult> ListRows(
            long id,
            [FromQuery] int skip = 0,
            [FromQuery] int take = 30,
            [FromQuery] bool includeTotal = true,
            CancellationToken ct = default)
        {
            var data = await _service.ListRowsAsync(id, skip, take, includeTotal, ct);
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

        /// <summary>删除全部数据行（保留列定义）</summary>
        [HttpDelete("{id:long}/rows")]
        public async Task<IActionResult> ClearAllRows(long id, CancellationToken ct)
        {
            try
            {
                var deleted = await _service.ClearAllRowsAsync(id, ct);
                return Ok(new
                {
                    success = true,
                    data = new { deleted },
                    message = deleted == 0 ? "无数据行" : $"已删除 {deleted} 行"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空中间表行失败 Id={Id}", id);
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

        [HttpPut("{id:long}/columns")]
        public async Task<IActionResult> SaveColumns(long id, [FromBody] LookupTableGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.SaveColumnsAsync(id, req, ct);
                return Ok(new { success = true, data, message = "列定义已保存" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("{id:long}/grid/append")]
        public async Task<IActionResult> AppendGrid(long id, [FromBody] LookupTableGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.AppendGridAsync(id, req, ct);
                return Ok(new { success = true, data, message = "已追加行" });
            }
            catch (Exception ex)
            {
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
