using System.Text.Json;
using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.WorkIntake;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/config/work-intake-profiles")]
    [Produces("application/json")]
    public class WorkIntakeProfileController : ControllerBase
    {
        private readonly IWorkIntakeService _intake;

        public WorkIntakeProfileController(IWorkIntakeService intake)
        {
            _intake = intake;
        }

        [HttpGet]
        public async Task<IActionResult> List(
            [FromQuery] bool? enable,
            [FromQuery] string? channelType,
            CancellationToken ct)
        {
            var list = await _intake.ListAsync(enable, channelType, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(Map)));
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            var p = await _intake.GetAsync(id, ct);
            if (p == null) return NotFound(ApiResponse.Fail("工单入口不存在", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(Map(p)));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] UpsertWorkIntakeProfileRequest req, CancellationToken ct)
        {
            try
            {
                var p = await _intake.CreateAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(Map(p), "已创建"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpsertWorkIntakeProfileRequest req, CancellationToken ct)
        {
            try
            {
                var p = await _intake.UpdateAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(Map(p), "已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            try
            {
                await _intake.DeleteAsync(id, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>试跑：原始值 → 产品匹配 →（可选）设备范围下发</summary>
        [HttpPost("{id:long}/resolve")]
        public async Task<IActionResult> Resolve(long id, [FromBody] WorkIntakeResolveBody body, CancellationToken ct)
        {
            try
            {
                var result = await _intake.ResolveAsync(new WorkIntakeResolveRequest
                {
                    IntakeProfileId = id,
                    RawValue = body?.RawValue,
                    Fields = body?.Fields,
                    Attributes = body?.Attributes,
                    Download = body?.Download,
                    TriggerSource = "api_trial",
                    Operator = body?.Operator ?? "trial",
                    FailureStrategy = body?.FailureStrategy ?? "AlarmOnly",
                    WorkOrderId = body?.WorkOrderId
                }, ct);
                return Ok(ApiResponse<object>.Ok(result, result.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>经入口收单：映射 → 收单 → 设备范围下发（推送/文件试跑）</summary>
        [HttpPost("{id:long}/receive")]
        public async Task<IActionResult> Receive(long id, [FromBody] WorkIntakeReceiveBody body, CancellationToken ct)
        {
            try
            {
                var result = await _intake.ReceiveViaIntakeAsync(new WorkIntakeReceiveRequest
                {
                    IntakeProfileId = id,
                    Payload = body?.Payload,
                    AutoDownloadRecipe = body?.AutoDownloadRecipe,
                    AutoStart = body?.AutoStart,
                    FailureStrategy = body?.FailureStrategy,
                    Operator = body?.Operator ?? "api",
                    UpdateIfExists = body?.UpdateIfExists,
                    RawValue = body?.RawValue
                }, ct);
                return Ok(ApiResponse<object>.Ok(result, result.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>DeviceSignal：按入口信号映射读设备并收单（无需导入映射）；可反写生成信号</summary>
        [HttpPost("{id:long}/receive-from-signals")]
        public async Task<IActionResult> ReceiveFromSignals(
            long id, [FromBody] WorkIntakeReceiveFromSignalsBody? body, CancellationToken ct)
        {
            try
            {
                var result = await _intake.ReceiveFromDeviceSignalsAsync(new WorkIntakeReceiveFromSignalsRequest
                {
                    IntakeProfileId = id,
                    AutoDownloadRecipe = body?.AutoDownloadRecipe,
                    AutoStart = body?.AutoStart,
                    Operator = body?.Operator ?? "api",
                    FailureStrategy = body?.FailureStrategy ?? "AlarmOnly",
                    TriggerWriteBack = body?.TriggerWriteBack,
                    TriggerRawValue = body?.TriggerRawValue
                }, ct);
                return Ok(ApiResponse<object>.Ok(result, result.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>立即按 Pull 配置拉取上游并收单；body 可覆盖 path/query/body/method（子前端输入参数等）</summary>
        [HttpPost("{id:long}/pull-now")]
        public async Task<IActionResult> PullNow(long id, [FromBody] WorkIntakePullNowBody? body, CancellationToken ct)
        {
            try
            {
                WorkIntakePullOverride? overrides = null;
                if (body != null && (body.Query != null || body.Body != null
                    || !string.IsNullOrWhiteSpace(body.Path) || !string.IsNullOrWhiteSpace(body.Method)))
                {
                    overrides = new WorkIntakePullOverride
                    {
                        Path = body.Path,
                        Query = body.Query,
                        Body = body.Body,
                        Method = body.Method
                    };
                }
                var result = await _intake.PullOnceAsync(id, overrides, ct);
                return Ok(ApiResponse<object>.Ok(result, result.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (HttpRequestException ex)
            {
                return BadRequest(ApiResponse.Fail($"上游请求失败: {ex.Message}", ErrorCodes.InvalidParameter));
            }
            catch (TaskCanceledException)
            {
                return BadRequest(ApiResponse.Fail("上游请求超时", ErrorCodes.InvalidParameter));
            }
        }

        private static object Map(Data.Entities.WorkIntakeProfile p) => new
        {
            p.Id,
            p.Name,
            p.ChannelType,
            p.ProductionLineId,
            p.DeviceName,
            p.StationId,
            p.Enable,
            p.ImportMappingId,
            p.SignalConfigId,
            p.SignalMappingJson,
            signalMapping = WorkIntakeSignalMappingParser.Parse(p.SignalMappingJson),
            p.ProductMatchProfileId,
            p.RecipeMatchProfileId,
            p.PullConfigJson,
            pullConfig = WorkIntakePullConfigParser.Parse(p.PullConfigJson),
            p.DownloadOnMatch,
            p.ClearUnstartedOnReceive,
            p.TraceMode,
            p.Description,
            p.CreatedAt,
            p.UpdatedAt
        };
    }

    public class WorkIntakeResolveBody
    {
        public string? RawValue { get; set; }
        public Dictionary<string, string>? Fields { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        public bool? Download { get; set; }
        public string? Operator { get; set; }
        public string? FailureStrategy { get; set; }
        public long? WorkOrderId { get; set; }
    }

    public class WorkIntakeReceiveBody
    {
        public JsonElement? Payload { get; set; }
        public bool? AutoDownloadRecipe { get; set; }
        public bool? AutoStart { get; set; }
        public string? FailureStrategy { get; set; }
        public string? Operator { get; set; }
        public bool? UpdateIfExists { get; set; }
        public string? RawValue { get; set; }
    }

    public class WorkIntakeReceiveFromSignalsBody
    {
        public bool? AutoDownloadRecipe { get; set; }
        public bool? AutoStart { get; set; }
        public string? Operator { get; set; }
        public string? FailureStrategy { get; set; }
        public bool? TriggerWriteBack { get; set; }
        public string? TriggerRawValue { get; set; }
    }

    public class WorkIntakePullNowBody
    {
        /// <summary>覆盖 pullConfig.path</summary>
        public string? Path { get; set; }
        /// <summary>合并到 pullConfig.query（同名覆盖）。GET→URL；POST→并入 JSON Body</summary>
        public Dictionary<string, string>? Query { get; set; }
        /// <summary>合并到 POST Body（同名覆盖 Query）</summary>
        public Dictionary<string, string>? Body { get; set; }
        /// <summary>可选覆盖 Method：GET / POST</summary>
        public string? Method { get; set; }
    }
}
