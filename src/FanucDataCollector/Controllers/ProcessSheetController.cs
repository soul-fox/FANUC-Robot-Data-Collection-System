using FanucDataCollector.Services.Common;
using FanucDataCollector.Services.Sheets;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api")]
    public class ProcessSheetController : ControllerBase
    {
        private readonly IProcessSheetService _service;
        private readonly IMySqlAutoIncrementReseedService _reseed;
        private readonly ILogger<ProcessSheetController> _logger;

        public ProcessSheetController(
            IProcessSheetService service,
            IMySqlAutoIncrementReseedService reseed,
            ILogger<ProcessSheetController> logger)
        {
            _service = service;
            _reseed = reseed;
            _logger = logger;
        }

        /// <summary>按设备列出工艺参数表</summary>
        [HttpGet("config/process-sheets")]
        public async Task<IActionResult> List([FromQuery] string deviceName, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return BadRequest(new { success = false, message = "deviceName 必填" });
            var data = await _service.ListByDeviceAsync(deviceName, ct);
            return Ok(new { success = true, data, message = $"共 {data.Count} 张表" });
        }

        [HttpGet("config/process-sheets/{id:long}")]
        public async Task<IActionResult> Get(long id, [FromQuery] bool includeRows = false, CancellationToken ct = default)
        {
            var data = await _service.GetAsync(id, includeRows, ct);
            if (data == null)
                return NotFound(new { success = false, message = "工艺参数表不存在" });
            return Ok(new { success = true, data });
        }

        [HttpGet("config/process-sheets/{id:long}/rows")]
        public async Task<IActionResult> ListRows(
            long id,
            [FromQuery] int skip = 0,
            [FromQuery] int take = 30,
            [FromQuery] bool includeTotal = true,
            CancellationToken ct = default)
        {
            try
            {
                var data = await _service.ListRowsAsync(id, skip, take, includeTotal, ct);
                return Ok(new { success = true, data });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>按行 Id 取单行（子前端另存为回填）</summary>
        [HttpGet("config/process-sheets/{id:long}/rows/{rowId:long}")]
        public async Task<IActionResult> GetRow(long id, long rowId, CancellationToken ct = default)
        {
            try
            {
                var data = await _service.GetRowAsync(id, rowId, ct);
                if (data == null)
                    return NotFound(new { success = false, message = "工艺行不存在" });
                return Ok(new { success = true, data });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("config/process-sheets")]
        public async Task<IActionResult> Create([FromBody] ProcessSheetCreateRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CreateAsync(req, ct);
                return Ok(new { success = true, data, message = "创建成功" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "创建工艺参数表失败");
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>复制工艺参数表（列 + 可选行）；可指定目标设备</summary>
        [HttpPost("config/process-sheets/{id:long}/clone")]
        public async Task<IActionResult> Clone(long id, [FromBody] ProcessSheetCloneRequest? req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CloneAsync(id, req, ct);
                return Ok(new { success = true, data, message = $"已复制为「{data.Name}」" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "复制工艺参数表失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPut("config/process-sheets/{id:long}")]
        public async Task<IActionResult> UpdateMeta(long id, [FromBody] ProcessSheetMetaRequest req, CancellationToken ct)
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

        /// <summary>整表保存（列/行/条件/单元格一次提交）</summary>
        [HttpPut("config/process-sheets/{id:long}/grid")]
        public async Task<IActionResult> SaveGrid(long id, [FromBody] ProcessSheetGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.SaveGridAsync(id, req, ct);
                return Ok(new { success = true, data, message = "表格已保存" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "保存工艺参数表失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>更新单行</summary>
        [HttpPut("config/process-sheets/{id:long}/rows/{rowId:long}")]
        public async Task<IActionResult> UpdateRow(long id, long rowId, [FromBody] ProcessSheetRowDto req, CancellationToken ct)
        {
            try
            {
                await _service.UpdateRowAsync(id, rowId, req, ct);
                return Ok(new { success = true, message = "工艺行已保存" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>另存前校验匹配条件是否唯一</summary>
        [HttpPost("config/process-sheets/{id:long}/rows/condition-unique")]
        public async Task<IActionResult> CheckUnique(long id, [FromBody] ProcessSheetConditionUniqueRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CheckConditionUniqueAsync(id, req, ct);
                return Ok(new { success = true, data, message = data.Message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>追加行（导入用，不先拉全表）</summary>
        [HttpPost("config/process-sheets/{id:long}/grid/append")]
        public async Task<IActionResult> AppendGrid(long id, [FromBody] ProcessSheetGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.AppendGridAsync(id, req, ct);
                return Ok(new { success = true, data, message = "已追加写入" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "追加工艺参数表失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>仅保存列（大表配置页，避免整表覆盖行）</summary>
        [HttpPut("config/process-sheets/{id:long}/columns")]
        public async Task<IActionResult> SaveColumns(long id, [FromBody] ProcessSheetGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.SaveColumnsAsync(id, req, ct);
                return Ok(new { success = true, data, message = "列定义已保存" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "保存工艺参数列失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>删除全部数据行（保留列定义）</summary>
        [HttpDelete("config/process-sheets/{id:long}/rows")]
        public async Task<IActionResult> ClearAllRows(long id, CancellationToken ct)
        {
            try
            {
                var deleted = await _service.ClearAllRowsAsync(id, ct);
                return Ok(new { success = true, data = new { deleted }, message = deleted == 0 ? "无数据行" : $"已删除 {deleted} 行" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空工艺参数表行失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>按行 Id 批量删除（分页模式下删行立即落库）</summary>
        [HttpPost("config/process-sheets/{id:long}/rows/batch-delete")]
        public async Task<IActionResult> DeleteRows(long id, [FromBody] BatchIdsRequest req, CancellationToken ct)
        {
            try
            {
                var deleted = await _service.DeleteRowsAsync(id, req?.Ids ?? new List<long>(), ct);
                return Ok(new
                {
                    success = true,
                    data = new { deleted },
                    message = deleted == 0 ? "未删除任何行" : $"已删除 {deleted} 行"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "批量删除工艺参数表行失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>删除单行</summary>
        [HttpDelete("config/process-sheets/{id:long}/rows/{rowId:long}")]
        public async Task<IActionResult> DeleteRow(long id, long rowId, CancellationToken ct)
        {
            try
            {
                var deleted = await _service.DeleteRowsAsync(id, new[] { rowId }, ct);
                return Ok(new
                {
                    success = true,
                    data = new { deleted },
                    message = deleted == 0 ? "行不存在或已删除" : "已删除"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "删除工艺参数表行失败 Id={Id} RowId={RowId}", id, rowId);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("config/process-sheets/{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            await _service.DeleteAsync(id, ct);
            return Ok(new { success = true, message = "已删除" });
        }

        [HttpPost("config/process-sheets/batch-delete")]
        public async Task<IActionResult> BatchDelete([FromBody] BatchIdsRequest req, CancellationToken ct)
        {
            var ids = req?.Ids ?? new List<long>();
            var n = await _service.DeleteManyAsync(ids, ct);
            return Ok(new { success = true, data = new { deleted = n }, message = $"已删除 {n} 张工艺表" });
        }

        /// <summary>
        /// 按当前数据重置工艺参数相关表 AUTO_INCREMENT（空表从 1 起；有数据则为 MAX(id)+1）。
        /// 删除表/行后序号不会自动回退时使用。
        /// </summary>
        [HttpPost("config/process-sheets/reset-auto-increment")]
        public async Task<IActionResult> ResetAutoIncrement(CancellationToken ct)
        {
            try
            {
                var data = await _reseed.ReseedAsync(ConfigTableIdentityGroups.ProcessSheet, ct);
                return Ok(new
                {
                    success = true,
                    data,
                    message = $"已重置 {data.Count} 张工艺相关表的自增序号"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "重置工艺表自增序号失败");
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("process-sheets/match")]
        public async Task<IActionResult> Match([FromBody] ProcessSheetMatchRequest req, CancellationToken ct)
        {
            var data = await _service.MatchAsync(req, ct);
            return Ok(new { success = true, data, message = data.Message });
        }

        [HttpPost("process-sheets/download")]
        public async Task<IActionResult> Download([FromBody] ProcessSheetMatchRequest req, CancellationToken ct)
        {
            var data = await _service.DownloadAsync(req, ct);
            return Ok(new
            {
                success = data.Success,
                data,
                message = data.Message
            });
        }
    }
}
