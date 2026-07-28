using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Upstream;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    /// <summary>上游工单收单（MES/ERP/导入共用入口）</summary>
    [ApiController]
    [Route("api/upstream/work-orders")]
    [Produces("application/json")]
    public class UpstreamWorkOrderController : ControllerBase
    {
        private readonly IWorkOrderReceiveService _receive;
        private readonly ModulesOptions _modules;
        private readonly ILogger<UpstreamWorkOrderController> _logger;

        public UpstreamWorkOrderController(
            IWorkOrderReceiveService receive,
            IOptions<ModulesOptions> modules,
            ILogger<UpstreamWorkOrderController> logger)
        {
            _receive = receive;
            _modules = modules.Value;
            _logger = logger;
        }

        /// <summary>单条收单（幂等：orderNo 或 source+externalId）</summary>
        [HttpPost("receive")]
        public async Task<IActionResult> Receive([FromBody] WorkOrderReceiveRequest req, CancellationToken ct)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            try
            {
                var result = await _receive.ReceiveAsync(req, ct);
                return Ok(new { success = result.Success, data = result, message = result.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "上游收单失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        /// <summary>批量收单</summary>
        [HttpPost("receive-batch")]
        public async Task<IActionResult> ReceiveBatch([FromBody] WorkOrderReceiveBatchRequest req, CancellationToken ct)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            try
            {
                var result = await _receive.ReceiveBatchAsync(req, ct);
                return Ok(new
                {
                    success = result.Failed == 0,
                    data = result,
                    message = $"批次 {result.BatchId}: 成功 {result.Succeeded}/{result.Total}"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "上游批量收单失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        /// <summary>收单审计日志</summary>
        [HttpGet("receive-logs")]
        public async Task<IActionResult> ListLogs([FromQuery] int limit = 50, [FromQuery] int offset = 0, CancellationToken ct = default)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            var (total, items) = await _receive.ListLogsAsync(limit, offset, ct);
            return Ok(new { success = true, data = new { total, items }, message = "ok" });
        }
    }
}
