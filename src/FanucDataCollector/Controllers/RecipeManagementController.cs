using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Recipe;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 阶段2：工艺配方配置 + 匹配预览 + 人工下发
    /// </summary>
    [ApiController]
    [Route("api/recipes")]
    [Produces("application/json")]
    public class RecipeManagementController : ControllerBase
    {
        private readonly DeviceCollectionDbContext _db;
        private readonly IRecipeManagementService _mgmt;
        private readonly IRecipeDownloadService _download;
        private readonly ModulesOptions _modules;
        private readonly ILogger<RecipeManagementController> _logger;

        public RecipeManagementController(
            DeviceCollectionDbContext db,
            IRecipeManagementService mgmt,
            IRecipeDownloadService download,
            IOptions<ModulesOptions> modules,
            ILogger<RecipeManagementController> logger)
        {
            _db = db;
            _mgmt = mgmt;
            _download = download;
            _modules = modules.Value;
            _logger = logger;
        }

        private IActionResult? RejectIfDisabled()
        {
            if (_modules.Recipe) return null;
            return StatusCode(403, ApiResponse.Fail("工艺模块未启用", ErrorCodes.ModuleDisabled));
        }

        // ---------- 配方 CRUD ----------

        [HttpGet("/api/config/recipes")]
        public async Task<IActionResult> ListRecipes(
            [FromQuery] long? productTypeId,
            [FromQuery] bool? enable,
            [FromQuery] string? recipeKind,
            CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _mgmt.ListRecipesAsync(productTypeId, enable, recipeKind, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapRecipeSummary)));
        }

        [HttpGet("/api/config/recipes/{id:long}")]
        public async Task<IActionResult> GetRecipe(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var recipe = await _mgmt.GetRecipeAsync(id, true, ct);
            if (recipe == null) return NotFound(ApiResponse.Fail("配方不存在", ErrorCodes.RecipeNotFound));
            return Ok(ApiResponse<object>.Ok(MapRecipeDetail(recipe)));
        }

        [HttpPost("/api/config/recipes")]
        public async Task<IActionResult> CreateRecipe([FromBody] CreateRecipeRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var entity = await _mgmt.CreateRecipeAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(MapRecipeSummary(entity), "配方已创建"));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("/api/config/recipes/{id:long}")]
        public async Task<IActionResult> UpdateRecipe(long id, [FromBody] UpdateRecipeRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var entity = await _mgmt.UpdateRecipeAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(MapRecipeSummary(entity), "配方已更新"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("配方不存在", ErrorCodes.RecipeNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("/api/config/recipes/{id:long}")]
        public async Task<IActionResult> DeleteRecipe(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                await _mgmt.DeleteRecipeAsync(id, ct);
                return Ok(ApiResponse.Ok("配方已删除"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("配方不存在", ErrorCodes.RecipeNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 匹配条件 ----------

        [HttpGet("/api/config/recipes/{recipeId:long}/match-conditions")]
        public async Task<IActionResult> ListConditions(long recipeId, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _mgmt.ListConditionsAsync(recipeId, ct);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost("/api/config/recipes/{recipeId:long}/match-conditions")]
        public async Task<IActionResult> CreateCondition(long recipeId, [FromBody] UpsertConditionRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var entity = await _mgmt.CreateConditionAsync(recipeId, req, ct);
                return Ok(ApiResponse<object>.Ok(MapCondition(entity), "条件已创建"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("配方不存在", ErrorCodes.RecipeNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("/api/config/recipe-match-conditions/{id:long}")]
        public async Task<IActionResult> UpdateCondition(long id, [FromBody] UpsertConditionRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var entity = await _mgmt.UpdateConditionAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(MapCondition(entity), "条件已更新"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("匹配条件不存在", ErrorCodes.InvalidParameter));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("/api/config/recipe-match-conditions/{id:long}")]
        public async Task<IActionResult> DeleteCondition(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                await _mgmt.DeleteConditionAsync(id, ct);
                return Ok(ApiResponse.Ok("条件已删除"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("匹配条件不存在", ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 参数项 ----------

        [HttpGet("/api/config/recipes/{recipeId:long}/parameters")]
        public async Task<IActionResult> ListParameters(long recipeId, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            List<EffectiveRecipeParameter> list;
            try
            {
                list = await _mgmt.ListEffectiveParametersAsync(recipeId, ct);
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("配方不存在", ErrorCodes.RecipeNotFound));
            }

            var signalIds = list
                .Where(p => p.SignalConfigId.HasValue && p.SignalConfigId.Value > 0)
                .Select(p => p.SignalConfigId!.Value)
                .Distinct()
                .ToList();
            var signals = signalIds.Count == 0
                ? new Dictionary<long, Options.Fanuc.FanucSignalConfig>()
                : await _db.SignalFanucConfigs.AsNoTracking()
                    .Where(s => signalIds.Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, ct);
            var deviceIds = signals.Values.Select(s => s.DeviceConfigId).Distinct().ToList();
            var devices = deviceIds.Count == 0
                ? new Dictionary<long, Options.DeviceConfigDto>()
                : await _db.DeviceConfigs.AsNoTracking()
                    .Where(d => deviceIds.Contains(d.Id))
                    .ToDictionaryAsync(d => d.Id, ct);

            var customNames = list
                .Where(p => !p.SignalConfigId.HasValue || p.SignalConfigId.Value <= 0)
                .Select(p => p.DeviceName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .ToList()!;
            var devicesByName = customNames.Count == 0
                ? new Dictionary<string, Options.DeviceConfigDto>(StringComparer.OrdinalIgnoreCase)
                : (await _db.DeviceConfigs.AsNoTracking()
                    .Where(d => customNames.Contains(d.DeviceName))
                    .ToListAsync(ct))
                  .GroupBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                  .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var enriched = list.Select(p =>
            {
                Options.Fanuc.FanucSignalConfig? sig = null;
                if (p.SignalConfigId.HasValue)
                    signals.TryGetValue(p.SignalConfigId.Value, out sig);

                string? deviceName = p.DeviceName;
                string? deviceType = null;
                string? signalName = p.SignalLabel;
                string? resolvedAddressType = p.AddressType;
                int? resolvedAddress = p.Address;

                if (sig != null)
                {
                    signalName ??= sig.SignalName;
                    resolvedAddressType ??= sig.AddressType;
                    resolvedAddress ??= sig.Address;
                    if (devices.TryGetValue(sig.DeviceConfigId, out var dev))
                    {
                        deviceName ??= dev.DeviceName;
                        deviceType = dev.DeviceType;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(deviceName) && devicesByName.TryGetValue(deviceName, out var customDev))
                {
                    deviceType = customDev.DeviceType;
                    signalName ??= resolvedAddressType != null && resolvedAddress != null
                        ? $"{resolvedAddressType}[{resolvedAddress}]"
                        : "自定义";
                }

                return new
                {
                    id = p.Id,
                    recipeId = p.RecipeId,
                    templateParameterId = p.TemplateParameterId,
                    sourceParameterId = p.SourceParameterId,
                    inherited = p.Inherited,
                    overridden = p.Overridden,
                    signalConfigId = p.SignalConfigId,
                    deviceName = p.DeviceName,
                    addressType = p.AddressType,
                    address = p.Address,
                    signalLabel = p.SignalLabel,
                    valueText = p.ValueText,
                    templateValueText = p.TemplateValueText,
                    sortOrder = p.SortOrder,
                    signalName,
                    resolvedAddressType,
                    resolvedAddress,
                    resolvedDeviceName = deviceName,
                    deviceType,
                    source = p.SignalConfigId.HasValue ? "signal" : "custom"
                };
            });

            return Ok(ApiResponse<object>.Ok(enriched));
        }

        [HttpPost("/api/config/recipes/{recipeId:long}/parameters")]
        public async Task<IActionResult> CreateParameter(long recipeId, [FromBody] UpsertParameterRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var entity = await _mgmt.CreateParameterAsync(recipeId, req, ct);
                return Ok(ApiResponse<object>.Ok(MapParameter(entity), "参数已创建"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("配方不存在", ErrorCodes.RecipeNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("/api/config/recipe-parameters/{id:long}")]
        public async Task<IActionResult> UpdateParameter(long id, [FromBody] UpsertParameterRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var entity = await _mgmt.UpdateParameterAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(MapParameter(entity), "参数已更新"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("参数项不存在", ErrorCodes.InvalidParameter));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("/api/config/recipe-parameters/{id:long}")]
        public async Task<IActionResult> DeleteParameter(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                await _mgmt.DeleteParameterAsync(id, ct);
                return Ok(ApiResponse.Ok("参数已删除"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("参数项不存在", ErrorCodes.InvalidParameter));
            }
        }

        // ---------- 匹配 / 预览 / 下发 ----------

        [HttpPost("match")]
        public async Task<IActionResult> Match([FromBody] RecipeMatchRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (req.ProductTypeId <= 0)
                return BadRequest(ApiResponse.Fail("productTypeId 必填", ErrorCodes.InvalidParameter));

            var result = await _download.MatchAsync(
                req.ProductTypeId,
                req.Attributes,
                req.TemplateRecipeId ?? req.RecipeMatchProfileId,
                ct);
            return Ok(ApiResponse<object>.Ok(new
            {
                message = result.Message,
                recipe = result.Recipe == null ? null : MapRecipeSummary(result.Recipe),
                candidates = result.Candidates.Select(MapRecipeSummary),
                templateRecipeId = req.TemplateRecipeId ?? req.RecipeMatchProfileId
            }));
        }

        [HttpPost("preview")]
        public async Task<IActionResult> Preview([FromBody] RecipeDownloadRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var preview = await _download.PreviewAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(preview));
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(ApiResponse.Fail(ex.Message, ErrorCodes.RecipeNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("download")]
        public async Task<IActionResult> Download([FromBody] RecipeDownloadRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var task = await _download.DownloadAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(MapTask(task), "下发已执行"));
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(ApiResponse.Fail(ex.Message, ErrorCodes.RecipeNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "工艺下发失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        [HttpGet("/api/recipe-downloads")]
        public async Task<IActionResult> ListDownloads(
            [FromQuery] long? workOrderId,
            [FromQuery] long? recipeId,
            [FromQuery] int limit = 50,
            [FromQuery] int offset = 0,
            CancellationToken ct = default)
        {
            if (RejectIfDisabled() is { } r) return r;
            var (total, items) = await _download.ListTasksAsync(workOrderId, recipeId, limit, offset, ct);
            return Ok(ApiResponse<object>.Ok(new
            {
                total,
                items = items.Select(t => new
                {
                    t.Id,
                    t.RecipeId,
                    t.TriggerSource,
                    t.WorkOrderId,
                    t.ProductTypeId,
                    t.Status,
                    t.FailureStrategy,
                    t.Operator,
                    t.Reason,
                    t.Message,
                    t.CreatedAt,
                    t.CompletedAt
                })
            }));
        }

        [HttpGet("/api/recipe-downloads/{id:long}")]
        public async Task<IActionResult> GetDownload(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var task = await _download.GetTaskAsync(id, ct);
            if (task == null) return NotFound(ApiResponse.Fail("下发任务不存在", ErrorCodes.RecipeDownloadNotFound));
            return Ok(ApiResponse<object>.Ok(MapTask(task)));
        }

        [HttpPost("/api/recipe-downloads/{id:long}/retry")]
        public async Task<IActionResult> RetryDownload(long id, [FromBody] RetryDownloadRequest? req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var task = await _download.RetryAsync(id, req?.Operator, req?.Reason, ct);
                return Ok(ApiResponse<object>.Ok(MapTask(task), "已重新下发"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("下发任务不存在", ErrorCodes.RecipeDownloadNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        private static object MapCondition(Data.Entities.RecipeMatchCondition c) => new
        {
            c.Id,
            c.RecipeId,
            c.AttributeKey,
            c.Operator,
            c.AttributeValue,
            c.DisplayOrder,
            c.CreatedAt
        };

        private static object MapParameter(Data.Entities.RecipeParameter p) => new
        {
            p.Id,
            p.RecipeId,
            p.SourceParameterId,
            p.SignalConfigId,
            p.DeviceName,
            p.AddressType,
            p.Address,
            p.SignalLabel,
            p.ValueText,
            p.SortOrder,
            p.CreatedAt
        };

        private static object MapRecipeSummary(Data.Entities.ProcessRecipe r) => new
        {
            r.Id,
            r.Name,
            r.ProductTypeId,
            r.RecipeKind,
            r.ParentRecipeId,
            r.Version,
            r.Priority,
            r.Enable,
            r.Description,
            r.CreatedAt,
            r.UpdatedAt
        };

        private static object MapRecipeDetail(Data.Entities.ProcessRecipe r) => new
        {
            r.Id,
            r.Name,
            r.ProductTypeId,
            r.RecipeKind,
            r.ParentRecipeId,
            r.Version,
            r.Priority,
            r.Enable,
            r.Description,
            r.CreatedAt,
            r.UpdatedAt,
            matchConditions = r.MatchConditions.OrderBy(c => c.DisplayOrder).Select(c => new
            {
                c.Id, c.RecipeId, c.AttributeKey, c.Operator, c.AttributeValue, c.DisplayOrder, c.CreatedAt
            }),
            parameters = r.Parameters.OrderBy(p => p.SortOrder).Select(p => new
            {
                p.Id, p.RecipeId, p.SourceParameterId, p.SignalConfigId, p.DeviceName, p.AddressType, p.Address, p.SignalLabel, p.ValueText, p.SortOrder, p.CreatedAt
            })
        };

        private static object MapTask(Data.Entities.RecipeDownloadTask t) => new
        {
            t.Id,
            t.RecipeId,
            t.TriggerSource,
            t.WorkOrderId,
            t.ProductTypeId,
            t.DeviceScope,
            t.Status,
            t.FailureStrategy,
            t.Operator,
            t.Reason,
            t.Message,
            t.CreatedAt,
            t.CompletedAt,
            items = t.Items?.Select(i => new
            {
                i.Id,
                i.TaskId,
                i.SignalConfigId,
                i.DeviceName,
                i.DeviceType,
                i.AddressType,
                i.Address,
                i.IntendedValue,
                i.Success,
                i.Message,
                i.ErrorCode,
                i.ClientTag,
                i.CreatedAt
            })
        };

        public class RecipeMatchRequest
        {
            public long ProductTypeId { get; set; }
            public Dictionary<string, string>? Attributes { get; set; }
            /// <summary>工艺模板 ID（取值方案组）</summary>
            public long? TemplateRecipeId { get; set; }
            /// <summary>与 TemplateRecipeId 同义（入口字段名）</summary>
            public long? RecipeMatchProfileId { get; set; }
        }

        public class RetryDownloadRequest
        {
            public string? Operator { get; set; }
            public string? Reason { get; set; }
        }
    }
}
