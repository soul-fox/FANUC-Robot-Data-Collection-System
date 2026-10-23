using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Upstream;
using FanucDataCollector.Services.WorkIntake;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace FanucDataCollector.Controllers
{
    /// <summary>上游工单收单（MES/ERP/导入共用入口）</summary>
    [ApiController]
    [Route("api/upstream/work-orders")]
    [Produces("application/json")]
    public class UpstreamWorkOrderController : ControllerBase
    {
        private readonly IWorkOrderReceiveService _receive;
        private readonly IWorkOrderImportMappingService _mapping;
        private readonly IWorkIntakeService _intake;
        private readonly ModulesOptions _modules;
        private readonly ILogger<UpstreamWorkOrderController> _logger;

        public UpstreamWorkOrderController(
            IWorkOrderReceiveService receive,
            IWorkOrderImportMappingService mapping,
            IWorkIntakeService intake,
            IOptions<ModulesOptions> modules,
            ILogger<UpstreamWorkOrderController> logger)
        {
            _receive = receive;
            _mapping = mapping;
            _intake = intake;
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

        /// <summary>按导入映射配置转换客户 JSON 后收单（包内多条会自动拆批）</summary>
        [HttpPost("receive-mapped")]
        public async Task<IActionResult> ReceiveMapped([FromBody] MappedReceiveRequest req, CancellationToken ct)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            try
            {
                var mappedItems = await _mapping.MapCustomerPayloadAsync(req.ProfileId, req.Payload, null, ct);
                if (mappedItems.Count > 1)
                {
                    foreach (var item in mappedItems)
                    {
                        if (req.AutoDownloadRecipe.HasValue) item.AutoDownloadRecipe = req.AutoDownloadRecipe.Value;
                        if (req.AutoStart.HasValue) item.AutoStart = req.AutoStart.Value;
                        if (!string.IsNullOrWhiteSpace(req.FailureStrategy)) item.FailureStrategy = req.FailureStrategy!;
                        if (!string.IsNullOrWhiteSpace(req.Operator)) item.Operator = req.Operator;
                        if (req.UpdateIfExists.HasValue) item.UpdateIfExists = req.UpdateIfExists.Value;
                    }

                    var batch = await _receive.ReceiveBatchAsync(new WorkOrderReceiveBatchRequest
                    {
                        SourceSystem = mappedItems[0].SourceSystem ?? "Import",
                        AutoDownloadRecipe = req.AutoDownloadRecipe ?? false,
                        AutoStart = req.AutoStart ?? false,
                        FailureStrategy = req.FailureStrategy ?? "AlarmOnly",
                        Operator = req.Operator,
                        UpdateIfExists = req.UpdateIfExists ?? true,
                        Items = mappedItems
                    }, ct);

                    return Ok(new
                    {
                        success = batch.Failed == 0,
                        data = batch,
                        message = $"批次 {batch.BatchId}: 成功 {batch.Succeeded}/{batch.Total}"
                    });
                }

                var mapped = mappedItems[0];
                if (req.AutoDownloadRecipe.HasValue) mapped.AutoDownloadRecipe = req.AutoDownloadRecipe.Value;
                if (req.AutoStart.HasValue) mapped.AutoStart = req.AutoStart.Value;
                if (!string.IsNullOrWhiteSpace(req.FailureStrategy)) mapped.FailureStrategy = req.FailureStrategy!;
                if (!string.IsNullOrWhiteSpace(req.Operator)) mapped.Operator = req.Operator;
                if (req.UpdateIfExists.HasValue) mapped.UpdateIfExists = req.UpdateIfExists.Value;

                var result = await _receive.ReceiveAsync(mapped, ct);
                return Ok(new
                {
                    success = result.Success,
                    data = new { mapped, result },
                    message = result.Message
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "映射收单失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        /// <summary>批量：客户 JSON 数组（或整包含 data/items）经同一映射配置后收单</summary>
        [HttpPost("receive-mapped-batch")]
        public async Task<IActionResult> ReceiveMappedBatch([FromBody] MappedReceiveBatchRequest req, CancellationToken ct)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            try
            {
                List<WorkOrderReceiveRequest> mappedItems;
                if (req.Payload.HasValue && req.Payload.Value.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
                {
                    mappedItems = await _mapping.MapCustomerPayloadAsync(req.ProfileId, req.Payload.Value, null, ct);
                }
                else
                {
                    // 兼容：Items 可能已是「每条记录」，也可能误传整包 —— 每条再拆一次后扁平化
                    var flat = new List<JsonElement>();
                    foreach (var raw in req.Items ?? new List<JsonElement>())
                        flat.AddRange(WorkOrderImportMappingService.ExtractRecordElements(raw));
                    mappedItems = await _mapping.MapManyAsync(req.ProfileId, flat, ct);
                }

                foreach (var item in mappedItems)
                {
                    item.AutoDownloadRecipe = req.AutoDownloadRecipe;
                    item.AutoStart = req.AutoStart;
                    item.FailureStrategy = req.FailureStrategy;
                    item.Operator = req.Operator;
                    item.UpdateIfExists = req.UpdateIfExists;
                    if (!string.IsNullOrWhiteSpace(req.SourceSystem))
                        item.SourceSystem = req.SourceSystem;
                }

                var batch = await _receive.ReceiveBatchAsync(new WorkOrderReceiveBatchRequest
                {
                    BatchId = req.BatchId,
                    SourceSystem = req.SourceSystem ?? "Import",
                    AutoDownloadRecipe = req.AutoDownloadRecipe,
                    AutoStart = req.AutoStart,
                    FailureStrategy = req.FailureStrategy,
                    Operator = req.Operator,
                    UpdateIfExists = req.UpdateIfExists,
                    Items = mappedItems
                }, ct);

                return Ok(new
                {
                    success = batch.Failed == 0,
                    data = batch,
                    message = $"批次 {batch.BatchId}: 成功 {batch.Succeeded}/{batch.Total}"
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "映射批量收单失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        /// <summary>经工单入口收单（绑定设备范围 + 可选产品匹配/下发）</summary>
        [HttpPost("receive-via-intake")]
        public async Task<IActionResult> ReceiveViaIntake([FromBody] IntakeReceiveRequest req, CancellationToken ct)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            try
            {
                var result = await _intake.ReceiveViaIntakeAsync(new WorkIntakeReceiveRequest
                {
                    IntakeProfileId = req.IntakeProfileId,
                    Payload = req.Payload,
                    AutoDownloadRecipe = req.AutoDownloadRecipe,
                    AutoStart = req.AutoStart,
                    FailureStrategy = req.FailureStrategy,
                    Operator = req.Operator,
                    UpdateIfExists = req.UpdateIfExists,
                    RawValue = req.RawValue
                }, ct);
                return Ok(new
                {
                    success = result.Success,
                    data = result,
                    message = result.Message
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "入口收单失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        /// <summary>批量：客户 JSON 数组经同一工单入口收单</summary>
        [HttpPost("receive-via-intake-batch")]
        public async Task<IActionResult> ReceiveViaIntakeBatch([FromBody] IntakeReceiveBatchRequest req, CancellationToken ct)
        {
            if (!_modules.Upstream || !_modules.WorkOrder)
                return StatusCode(403, ApiResponse.Fail("Upstream/WorkOrder 模块未启用", ErrorCodes.ModuleDisabled));

            try
            {
                var results = new List<WorkIntakeReceiveResult>();
                var ok = 0;
                var fail = 0;
                foreach (var item in req.Items ?? new List<JsonElement>())
                {
                    var one = await _intake.ReceiveViaIntakeAsync(new WorkIntakeReceiveRequest
                    {
                        IntakeProfileId = req.IntakeProfileId,
                        Payload = item,
                        AutoDownloadRecipe = req.AutoDownloadRecipe,
                        AutoStart = req.AutoStart,
                        FailureStrategy = req.FailureStrategy,
                        Operator = req.Operator,
                        UpdateIfExists = req.UpdateIfExists
                    }, ct);
                    results.Add(one);
                    if (one.Success) ok++;
                    else fail++;
                }

                return Ok(new
                {
                    success = fail == 0,
                    data = new { total = results.Count, succeeded = ok, failed = fail, results },
                    message = $"入口批次：成功 {ok}/{results.Count}"
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "入口批量收单失败");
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
