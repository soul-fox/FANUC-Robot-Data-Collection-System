using FanucDataCollector.Services.Events;
using FanucDataCollector.Services.Events.ActionFlows;
using FanucDataCollector.Services.Events.Actions;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/config/action-flows")]
    [Produces("application/json")]
    public class ActionFlowController : ControllerBase
    {
        private readonly IActionFlowService _service;
        private readonly IActionFlowExecutor _executor;
        private readonly ILogger<ActionFlowController> _logger;

        public ActionFlowController(
            IActionFlowService service,
            IActionFlowExecutor executor,
            ILogger<ActionFlowController> logger)
        {
            _service = service;
            _executor = executor;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool? enable, CancellationToken ct)
        {
            var data = await _service.ListAsync(enable, ct);
            return Ok(new { success = true, data, message = $"共 {data.Count} 条动作流" });
        }

        /// <summary>
        /// 查表暂存名目录：扫描动作库各动作流中 LookupEnrich 的 stageName，
        /// 并合并设备级运行时暂存（供下发/读缝隙下拉多选）。
        /// </summary>
        [HttpGet("staged-filters")]
        public async Task<IActionResult> ListStagedFilters(
            [FromQuery] string? deviceName,
            CancellationToken ct)
        {
            var data = await _service.ListStagedFilterCatalogAsync(deviceName, ct);
            return Ok(new { success = true, data, message = $"共 {data.Count} 个暂存名" });
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            var data = await _service.GetAsync(id, ct);
            if (data == null) return NotFound(new { success = false, message = "动作流不存在" });
            return Ok(new { success = true, data });
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] ActionFlowUpsertRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.CreateAsync(req ?? new ActionFlowUpsertRequest(), ct);
                return Ok(new { success = true, data, message = "创建成功" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "创建动作流失败");
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] ActionFlowUpsertRequest req, CancellationToken ct)
        {
            try
            {
                var data = await _service.UpdateAsync(id, req ?? new ActionFlowUpsertRequest(), ct);
                if (data == null) return NotFound(new { success = false, message = "动作流不存在" });
                return Ok(new { success = true, data, message = "保存成功" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "更新动作流失败 Id={Id}", id);
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            try
            {
                var ok = await _service.DeleteAsync(id, ct);
                if (!ok) return NotFound(new { success = false, message = "动作流不存在" });
                return Ok(new { success = true, message = "已删除" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        /// <summary>用线性 actions 覆盖画布（迁移旧触发规则）</summary>
        [HttpPost("{id:long}/import-actions")]
        public async Task<IActionResult> ImportActions(
            long id,
            [FromBody] List<TriggerRuleAction>? actions,
            CancellationToken ct)
        {
            var data = await _service.ImportFromActionsAsync(id, actions ?? new(), ct);
            if (data == null) return NotFound(new { success = false, message = "动作流不存在" });
            return Ok(new { success = true, data, message = "已导入为线性画布" });
        }

        /// <summary>
        /// 手动/子前端执行动作流。
        /// 控件绑定：保存 actionFlowId，点击时调本接口并传入 MatchAttributes（绑定键）。
        /// </summary>
        [HttpPost("{id:long}/execute")]
        public async Task<IActionResult> Execute(
            long id,
            [FromBody] ActionFlowExecuteRequest? req,
            CancellationToken ct)
        {
            req ??= new ActionFlowExecuteRequest();
            var ctx = new TriggerActionContext
            {
                Rule = new TriggerRule
                {
                    Id = 0,
                    DeviceName = req.DeviceName ?? string.Empty,
                    SignalName = req.SignalName ?? "SubFrontend",
                    Actions = null,
                    ActionFlowId = id
                },
                DeviceName = req.DeviceName ?? string.Empty,
                SignalName = req.SignalName ?? "SubFrontend",
                SignalValue = req.SignalValue,
                WorkOrderId = req.WorkOrderId,
                ProductId = req.ProductId,
                SessionId = req.SessionId
            };

            if (req.MatchAttributes != null)
            {
                foreach (var kv in req.MatchAttributes)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    ctx.MatchAttributes[kv.Key] = kv.Value ?? string.Empty;
                }
            }

            if (req.Vars != null)
            {
                foreach (var kv in req.Vars)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    ctx.Vars[kv.Key] = kv.Value ?? string.Empty;
                }
            }

            if (!string.IsNullOrWhiteSpace(req.Operator))
                ctx.Vars["operator"] = req.Operator!;

            ctx.Vars["source"] = string.IsNullOrWhiteSpace(req.Source) ? "SubFrontend" : req.Source!;

            try
            {
                var result = await _executor.ExecuteByIdAsync(id, ctx, ct);
                return Ok(new
                {
                    success = result.Success,
                    data = result,
                    message = result.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "执行动作流失败 Id={Id}", id);
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        /// <summary>已注册原子动作类型（画布调色板）</summary>
        [HttpGet("catalog/actions")]
        public IActionResult Catalog([FromServices] IEnumerable<ITriggerActionHandler> handlers)
        {
            var items = handlers
                .GroupBy(h => h.Type, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Key)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(t => new { type = t, kind = "Execute" })
                .ToList();

            var control = new[]
            {
                new { type = "Start", kind = "Start" },
                new { type = "End", kind = "End" },
                new { type = "BranchByRange", kind = "BranchByRange" },
                new { type = "CallFlow", kind = "CallFlow" }
            };

            return Ok(new { success = true, data = new { control, actions = items } });
        }
    }
}
