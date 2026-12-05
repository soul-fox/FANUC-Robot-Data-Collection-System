using FanucDataCollector.Services.Common;
using FanucDataCollector.Services.SegmentProcessNs;
using FanucDataCollector.Services.Sheets;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api")]
    public class SegmentProcessController : ControllerBase
    {
        private readonly ISegmentProcessService _service;
        private readonly IMySqlAutoIncrementReseedService _reseed;
        private readonly ILogger<SegmentProcessController> _logger;

        public SegmentProcessController(
            ISegmentProcessService service,
            IMySqlAutoIncrementReseedService reseed,
            ILogger<SegmentProcessController> logger)
        {
            _service = service;
            _reseed = reseed;
            _logger = logger;
        }

        [HttpGet("config/segment-process-libraries")]
        public async Task<IActionResult> List([FromQuery] string deviceName, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
                return BadRequest(new { success = false, message = "deviceName 必填" });
            var data = await _service.ListByDeviceAsync(deviceName, ct);
            return Ok(new { success = true, data, message = $"共 {data.Count} 个库" });
        }

        [HttpGet("config/segment-process-libraries/{id:long}")]
        public async Task<IActionResult> Get(long id, [FromQuery] bool includeRows = false, CancellationToken ct = default)
        {
            var data = await _service.GetAsync(id, includeRows, ct);
            if (data == null)
                return NotFound(new { success = false, message = "分段工艺库不存在" });
            return Ok(new { success = true, data });
        }

        [HttpGet("config/segment-process-libraries/{id:long}/rows")]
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
        [HttpGet("config/segment-process-libraries/{id:long}/rows/{rowId:long}")]
        public async Task<IActionResult> GetRow(long id, long rowId, CancellationToken ct = default)
        {
            try
            {
                var data = await _service.GetRowAsync(id, rowId, ct);
                if (data == null)
                    return NotFound(new { success = false, message = "分段工艺行不存在" });
                return Ok(new { success = true, data });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("config/segment-process-libraries")]
        public async Task<IActionResult> Create([FromBody] SegmentProcessLibraryCreateRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CreateAsync(req, ct);
                return Ok(new { success = true, data, message = "创建成功" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "创建分段工艺库失败");
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>复制分段工艺库（列/写入组 + 可选行）；可指定目标设备</summary>
        [HttpPost("config/segment-process-libraries/{id:long}/clone")]
        public async Task<IActionResult> Clone(long id, [FromBody] SegmentProcessLibraryCloneRequest? req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CloneAsync(id, req, ct);
                return Ok(new { success = true, data, message = $"已复制为「{data.Name}」" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "复制分段工艺库失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPut("config/segment-process-libraries/{id:long}")]
        public async Task<IActionResult> UpdateMeta(long id, [FromBody] SegmentProcessLibraryMetaRequest req, CancellationToken ct)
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

        [HttpPut("config/segment-process-libraries/{id:long}/grid")]
        public async Task<IActionResult> SaveGrid(long id, [FromBody] SegmentProcessLibraryGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.SaveGridAsync(id, req, ct);
                return Ok(new { success = true, data, message = "表格已保存" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "保存分段工艺库表格失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>更新单行</summary>
        [HttpPut("config/segment-process-libraries/{id:long}/rows/{rowId:long}")]
        public async Task<IActionResult> UpdateRow(long id, long rowId, [FromBody] SegmentProcessRowDto req, CancellationToken ct)
        {
            try
            {
                await _service.UpdateRowAsync(id, rowId, req, ct);
                return Ok(new { success = true, message = "分段工艺行已保存" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost("config/segment-process-libraries/{id:long}/rows/condition-unique")]
        public async Task<IActionResult> CheckUnique(long id, [FromBody] SegmentConditionUniqueRequest req, CancellationToken ct)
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
        [HttpPost("config/segment-process-libraries/{id:long}/grid/append")]
        public async Task<IActionResult> AppendGrid(long id, [FromBody] SegmentProcessLibraryGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.AppendGridAsync(id, req, ct);
                return Ok(new { success = true, data, message = "已追加写入" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "追加分段工艺库失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>仅保存列与写入组（大库配置页）</summary>
        [HttpPut("config/segment-process-libraries/{id:long}/structure")]
        public async Task<IActionResult> SaveStructure(long id, [FromBody] SegmentProcessLibraryGridRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.SaveStructureAsync(id, req, ct);
                return Ok(new { success = true, data, message = "列与写入组已保存" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "保存分段工艺结构失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>库级条件列汇总（按槽位）</summary>
        [HttpGet("config/segment-process-libraries/{id:long}/condition-columns")]
        public async Task<IActionResult> ListConditionColumns(long id, CancellationToken ct)
        {
            try
            {
                var data = await _service.ListConditionColumnsAsync(id, ct);
                return Ok(new { success = true, data, message = $"共 {data.Count} 个条件列槽位" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>库级批量应用条件列元数据（保留各行期望值）</summary>
        [HttpPut("config/segment-process-libraries/{id:long}/condition-columns")]
        public async Task<IActionResult> ApplyConditionColumns(
            long id, [FromBody] SegmentConditionColumnsApplyRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.ApplyConditionColumnsAsync(id, req, ct);
                return Ok(new { success = true, data, message = data.Message });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "应用分段库条件列失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>删除全部数据行（保留列与写入组）</summary>
        [HttpDelete("config/segment-process-libraries/{id:long}/rows")]
        public async Task<IActionResult> ClearAllRows(long id, CancellationToken ct)
        {
            try
            {
                var deleted = await _service.ClearAllRowsAsync(id, ct);
                return Ok(new { success = true, data = new { deleted }, message = deleted == 0 ? "无数据行" : $"已删除 {deleted} 行" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空分段工艺库行失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>按行 Id 批量删除（分页模式下删行立即落库）</summary>
        [HttpPost("config/segment-process-libraries/{id:long}/rows/batch-delete")]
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
                _logger.LogWarning(ex, "批量删除分段工艺库行失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>删除单行</summary>
        [HttpDelete("config/segment-process-libraries/{id:long}/rows/{rowId:long}")]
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
                _logger.LogWarning(ex, "删除分段工艺库行失败 Id={Id} RowId={RowId}", id, rowId);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("config/segment-process-libraries/{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            await _service.DeleteAsync(id, ct);
            return Ok(new { success = true, message = "已删除" });
        }

        [HttpPost("config/segment-process-libraries/batch-delete")]
        public async Task<IActionResult> BatchDelete([FromBody] BatchIdsRequest req, CancellationToken ct)
        {
            var ids = req?.Ids ?? new List<long>();
            var n = await _service.DeleteManyAsync(ids, ct);
            return Ok(new { success = true, data = new { deleted = n }, message = $"已删除 {n} 个分段库" });
        }

        /// <summary>
        /// 按当前数据重置分段工艺相关表 AUTO_INCREMENT（空表从 1 起；有数据则为 MAX(id)+1）。
        /// </summary>
        [HttpPost("config/segment-process-libraries/reset-auto-increment")]
        public async Task<IActionResult> ResetAutoIncrement(CancellationToken ct)
        {
            try
            {
                var data = await _reseed.ReseedAsync(ConfigTableIdentityGroups.SegmentProcess, ct);
                return Ok(new
                {
                    success = true,
                    data,
                    message = $"已重置 {data.Count} 张分段工艺相关表的自增序号"
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "重置分段工艺库自增序号失败");
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>试跑：只匹配不缓存</summary>
        [HttpPost("segment-process/preview")]
        public async Task<IActionResult> Preview([FromBody] SegmentProcessCollectRequest req, CancellationToken ct)
        {
            var data = await _service.PreviewMatchAsync(req, ct);
            return Ok(new { success = data.Success, data, message = data.Message });
        }

        /// <summary>按属性 JSON 筛选可命中工艺行（可选用 Active 工单 / 带缝隙完整试匹配）</summary>
        [HttpPost("segment-process/filter-rows")]
        public async Task<IActionResult> FilterRows([FromBody] SegmentProcessFilterRowsRequest req, CancellationToken ct)
        {
            var data = await _service.FilterRowsAsync(req, ct);
            return Ok(new { success = data.Success, data, message = data.Message });
        }

        /// <summary>信号①：读缝隙并缓存</summary>
        [HttpPost("segment-process/collect")]
        public async Task<IActionResult> Collect([FromBody] SegmentProcessCollectRequest req, CancellationToken ct)
        {
            var data = await _service.CollectAsync(req, ct);
            return Ok(new { success = data.Success, data, message = data.Message });
        }

        /// <summary>信号②：下发 Ready 会话</summary>
        [HttpPost("segment-process/download")]
        public async Task<IActionResult> Download([FromBody] SegmentProcessDownloadRequest req, CancellationToken ct)
        {
            var data = await _service.DownloadReadyAsync(req, ct);
            return Ok(new { success = data.Success, data, message = data.Message });
        }
    }
}
