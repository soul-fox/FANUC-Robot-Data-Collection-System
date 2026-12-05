using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Helpers;
using FanucDataCollector.Options;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/work-orders")]
    [Produces("application/json")]
    public class WorkOrderManagementController : ControllerBase
    {
        private readonly DeviceCollectionDbContext _db;
        private readonly IWorkOrderManagementService _service;
        private readonly IWorkExecutionService _execution;
        private readonly IWorkOrderPlanService _plan;
        private readonly ModulesOptions _modules;
        private readonly ILogger<WorkOrderManagementController> _logger;

        public WorkOrderManagementController(
            DeviceCollectionDbContext db,
            IWorkOrderManagementService service,
            IWorkExecutionService execution,
            IWorkOrderPlanService plan,
            IOptions<ModulesOptions> modules,
            ILogger<WorkOrderManagementController> logger)
        {
            _db = db;
            _service = service;
            _execution = execution;
            _plan = plan;
            _modules = modules.Value;
            _logger = logger;
        }

        private IActionResult? RejectIfDisabled()
        {
            if (_modules.WorkOrder) return null;
            return StatusCode(403, ApiResponse.Fail("工单模块未启用", ErrorCodes.ModuleDisabled));
        }

        // ---------- 产线 / 工位 ----------

        [HttpGet("/api/config/production-lines")]
        public async Task<IActionResult> GetLines(CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _db.ProductionLines.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost("/api/config/production-lines")]
        public async Task<IActionResult> CreateLine([FromBody] UpsertLineRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.Name))
                return BadRequest(ApiResponse.Fail("编码与名称必填", ErrorCodes.InvalidParameter));
            var entity = new ProductionLine
            {
                Code = req.Code.Trim(),
                Name = req.Name.Trim(),
                Description = req.Description,
                Enable = req.Enable ?? true,
                CreatedAt = DateTime.UtcNow
            };
            _db.ProductionLines.Add(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "产线已创建"));
        }

        [HttpPut("/api/config/production-lines/{id:long}")]
        public async Task<IActionResult> UpdateLine(long id, [FromBody] UpsertLineRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await _db.ProductionLines.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("产线不存在", ErrorCodes.InvalidParameter));
            if (!string.IsNullOrWhiteSpace(req.Code)) entity.Code = req.Code.Trim();
            if (!string.IsNullOrWhiteSpace(req.Name)) entity.Name = req.Name.Trim();
            if (req.Description != null) entity.Description = req.Description;
            if (req.Enable.HasValue) entity.Enable = req.Enable.Value;
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "产线已更新"));
        }

        [HttpDelete("/api/config/production-lines/{id:long}")]
        public async Task<IActionResult> DeleteLine(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await _db.ProductionLines.Include(l => l.Stations).FirstOrDefaultAsync(l => l.Id == id, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("产线不存在", ErrorCodes.InvalidParameter));
            if (entity.Stations.Any())
                return BadRequest(ApiResponse.Fail("产线下仍有工位，无法删除", ErrorCodes.InvalidParameter));
            if (await _db.WorkOrders.AnyAsync(w => w.ProductionLineId == id, ct))
                return BadRequest(ApiResponse.Fail("产线下仍有工单，无法删除", ErrorCodes.InvalidParameter));
            _db.ProductionLines.Remove(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse.Ok("产线已删除"));
        }

        [HttpGet("/api/config/production-lines/{lineId:long}/stations")]
        public async Task<IActionResult> GetStations(long lineId, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _db.Stations.AsNoTracking()
                .Where(s => s.ProductionLineId == lineId)
                .OrderBy(s => s.Code)
                .ToListAsync(ct);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost("/api/config/production-lines/{lineId:long}/stations")]
        public async Task<IActionResult> CreateStation(long lineId, [FromBody] UpsertStationRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (!await _db.ProductionLines.AnyAsync(l => l.Id == lineId, ct))
                return NotFound(ApiResponse.Fail("产线不存在", ErrorCodes.InvalidParameter));
            if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.Name))
                return BadRequest(ApiResponse.Fail("编码与名称必填", ErrorCodes.InvalidParameter));
            var entity = new Station
            {
                ProductionLineId = lineId,
                Code = req.Code.Trim(),
                Name = req.Name.Trim(),
                DeviceConfigId = req.DeviceConfigId,
                Description = req.Description,
                Enable = req.Enable ?? true,
                CreatedAt = DateTime.UtcNow
            };
            _db.Stations.Add(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "工位已创建"));
        }

        [HttpPut("/api/config/stations/{id:long}")]
        public async Task<IActionResult> UpdateStation(long id, [FromBody] UpsertStationRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await _db.Stations.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("工位不存在", ErrorCodes.InvalidParameter));
            if (!string.IsNullOrWhiteSpace(req.Code)) entity.Code = req.Code.Trim();
            if (!string.IsNullOrWhiteSpace(req.Name)) entity.Name = req.Name.Trim();
            if (req.DeviceConfigId.HasValue) entity.DeviceConfigId = req.DeviceConfigId;
            if (req.Description != null) entity.Description = req.Description;
            if (req.Enable.HasValue) entity.Enable = req.Enable.Value;
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "工位已更新"));
        }

        [HttpDelete("/api/config/stations/{id:long}")]
        public async Task<IActionResult> DeleteStation(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await _db.Stations.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("工位不存在", ErrorCodes.InvalidParameter));
            if (await _db.WorkOrders.AnyAsync(w => w.StationId == id, ct))
                return BadRequest(ApiResponse.Fail("工位下仍有工单，无法删除", ErrorCodes.InvalidParameter));
            _db.Stations.Remove(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse.Ok("工位已删除"));
        }

        // ---------- 工单运行时设置（开工并发等） ----------

        [HttpGet("/api/config/work-order-runtime-settings")]
        public async Task<IActionResult> GetRuntimeSettings(CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await EnsureRuntimeSettingsAsync(ct);
            return Ok(ApiResponse<object>.Ok(new
            {
                entity.Id,
                startConcurrencyMode = entity.StartConcurrencyMode,
                UpdatedAt = DateTimeUtc.AssumeUtc(entity.UpdatedAt)
            }));
        }

        [HttpPut("/api/config/work-order-runtime-settings")]
        public async Task<IActionResult> UpdateRuntimeSettings(
            [FromBody] UpsertWorkOrderRuntimeSettingsRequest req,
            CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var mode = (req.StartConcurrencyMode ?? "").Trim();
            if (!IsValidStartConcurrencyMode(mode))
            {
                return BadRequest(ApiResponse.Fail(
                    "startConcurrencyMode 仅支持 Multi 或 SinglePerLineDevice",
                    ErrorCodes.InvalidParameter));
            }

            var entity = await EnsureRuntimeSettingsAsync(ct);
            entity.StartConcurrencyMode = mode;
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(new
            {
                entity.Id,
                startConcurrencyMode = entity.StartConcurrencyMode,
                UpdatedAt = DateTimeUtc.AssumeUtc(entity.UpdatedAt)
            }, "工单运行时设置已更新"));
        }

        private async Task<WorkOrderRuntimeSetting> EnsureRuntimeSettingsAsync(CancellationToken ct)
        {
            var entity = await _db.WorkOrderRuntimeSettings.FirstOrDefaultAsync(s => s.Id == 1, ct);
            if (entity != null) return entity;
            entity = new WorkOrderRuntimeSetting
            {
                Id = 1,
                StartConcurrencyMode = "SinglePerLineDevice",
                UpdatedAt = DateTime.UtcNow
            };
            _db.WorkOrderRuntimeSettings.Add(entity);
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        /// <summary>
        /// 规范化计算规则 JSON。空串→null（清空）；非法 JSON→false。
        /// </summary>
        private static bool TryNormalizeComputeRuleJson(string? raw, out string? normalized, out string? error)
        {
            normalized = null;
            error = null;
            if (raw == null)
            {
                // 创建时未传 = 不设；更新时由调用方判断 null 表示不改
                return true;
            }
            var text = raw.Trim();
            if (text.Length == 0 || text == "null")
            {
                normalized = null;
                return true;
            }
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                {
                    error = "计算规则须为 JSON 对象";
                    return false;
                }
                normalized = text;
                return true;
            }
            catch (Exception ex)
            {
                error = "计算规则 JSON 无法解析：" + ex.Message;
                return false;
            }
        }

        private static bool IsValidStartConcurrencyMode(string mode) =>
            string.Equals(mode, "Multi", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "SinglePerLineDevice", StringComparison.OrdinalIgnoreCase);

        // ---------- 工单类型 / 属性 ----------

        [HttpGet("/api/config/work-order-types")]
        public async Task<IActionResult> GetTypes(CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _db.WorkOrderTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
            foreach (var t in list)
                t.CreatedAt = DateTimeUtc.AssumeUtc(t.CreatedAt);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost("/api/config/work-order-types")]
        public async Task<IActionResult> CreateType([FromBody] UpsertWorkOrderTypeRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (string.IsNullOrWhiteSpace(req.Name))
                return BadRequest(ApiResponse.Fail("名称必填", ErrorCodes.InvalidParameter));
            var entity = new WorkOrderType
            {
                Name = req.Name.Trim(),
                Description = req.Description,
                ProductionLineId = req.ProductionLineId,
                Enable = req.Enable ?? true,
                CreatedAt = DateTime.UtcNow
            };
            _db.WorkOrderTypes.Add(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "工单类型已创建"));
        }

        [HttpPut("/api/config/work-order-types/{id:long}")]
        public async Task<IActionResult> UpdateType(long id, [FromBody] UpsertWorkOrderTypeRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await _db.WorkOrderTypes.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("工单类型不存在", ErrorCodes.WorkOrderTypeNotFound));
            if (!string.IsNullOrWhiteSpace(req.Name)) entity.Name = req.Name.Trim();
            if (req.Description != null) entity.Description = req.Description;
            entity.ProductionLineId = req.ProductionLineId;
            if (req.Enable.HasValue) entity.Enable = req.Enable.Value;
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "工单类型已更新"));
        }

        [HttpDelete("/api/config/work-order-types/{id:long}")]
        public async Task<IActionResult> DeleteType(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (await _db.WorkOrders.AnyAsync(w => w.WorkOrderTypeId == id, ct))
                return BadRequest(ApiResponse.Fail("该类型下仍有工单，无法删除", ErrorCodes.InvalidParameter));
            var entity = await _db.WorkOrderTypes.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("工单类型不存在", ErrorCodes.WorkOrderTypeNotFound));
            _db.WorkOrderTypes.Remove(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse.Ok("工单类型已删除"));
        }

        [HttpGet("/api/config/work-order-types/{typeId:long}/attributes")]
        public async Task<IActionResult> GetAttributes(long typeId, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var list = await _db.WorkOrderAttributeDefinitions.AsNoTracking()
                .Where(a => a.WorkOrderTypeId == typeId)
                .OrderBy(a => a.DisplayOrder).ThenBy(a => a.Id)
                .ToListAsync(ct);
            foreach (var a in list)
                a.CreatedAt = DateTimeUtc.AssumeUtc(a.CreatedAt);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpPost("/api/config/work-order-types/{typeId:long}/attributes")]
        public async Task<IActionResult> CreateAttribute(long typeId, [FromBody] UpsertWorkOrderAttrRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (!await _db.WorkOrderTypes.AnyAsync(t => t.Id == typeId, ct))
                return NotFound(ApiResponse.Fail("工单类型不存在", ErrorCodes.WorkOrderTypeNotFound));
            if (string.IsNullOrWhiteSpace(req.AttributeKey) || string.IsNullOrWhiteSpace(req.AttributeName))
                return BadRequest(ApiResponse.Fail("适配键与属性名称必填", ErrorCodes.InvalidParameter));

            var key = req.AttributeKey.Trim();
            // 区分大小写唯一（需列 collation 为 utf8mb4_bin，见 20260905_wo_attr_key_case_sensitive.sql）
            var dup = await _db.WorkOrderAttributeDefinitions.AsNoTracking()
                .AnyAsync(a => a.WorkOrderTypeId == typeId && a.AttributeKey == key, ct);
            if (dup)
                return BadRequest(ApiResponse.Fail("同类型下适配键已存在（区分大小写）", ErrorCodes.InvalidParameter));

            if (!TryNormalizeComputeRuleJson(req.ComputeRuleJson, out var computeJson, out var computeErr))
                return BadRequest(ApiResponse.Fail(computeErr ?? "计算规则 JSON 格式无效", ErrorCodes.InvalidParameter));

            var entity = new WorkOrderAttributeDefinition
            {
                WorkOrderTypeId = typeId,
                AttributeKey = key,
                AttributeName = req.AttributeName.Trim(),
                DataType = string.IsNullOrWhiteSpace(req.DataType) ? "string" : req.DataType!,
                IsRequired = req.IsRequired ?? false,
                DisplayOrder = req.DisplayOrder ?? 0,
                ComputeRuleJson = computeJson,
                CreatedAt = DateTime.UtcNow
            };
            _db.WorkOrderAttributeDefinitions.Add(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "属性已创建"));
        }

        [HttpPut("/api/config/work-order-attributes/{id:long}")]
        public async Task<IActionResult> UpdateAttribute(long id, [FromBody] UpsertWorkOrderAttrRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var entity = await _db.WorkOrderAttributeDefinitions.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("属性不存在", ErrorCodes.InvalidParameter));
            if (!string.IsNullOrWhiteSpace(req.AttributeKey))
            {
                var key = req.AttributeKey.Trim();
                var dup = await _db.WorkOrderAttributeDefinitions.AsNoTracking()
                    .AnyAsync(a => a.WorkOrderTypeId == entity.WorkOrderTypeId
                                   && a.Id != id
                                   && a.AttributeKey == key, ct);
                if (dup)
                    return BadRequest(ApiResponse.Fail("同类型下适配键已存在（区分大小写）", ErrorCodes.InvalidParameter));
                entity.AttributeKey = key;
            }
            if (!string.IsNullOrWhiteSpace(req.AttributeName)) entity.AttributeName = req.AttributeName.Trim();
            if (!string.IsNullOrWhiteSpace(req.DataType)) entity.DataType = req.DataType!;
            if (req.IsRequired.HasValue) entity.IsRequired = req.IsRequired.Value;
            if (req.DisplayOrder.HasValue) entity.DisplayOrder = req.DisplayOrder.Value;
            if (req.ComputeRuleJson != null)
            {
                if (!TryNormalizeComputeRuleJson(req.ComputeRuleJson, out var computeJson, out var computeErr))
                    return BadRequest(ApiResponse.Fail(computeErr ?? "计算规则 JSON 格式无效", ErrorCodes.InvalidParameter));
                entity.ComputeRuleJson = computeJson;
            }
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(entity, "属性已更新"));
        }

        [HttpDelete("/api/config/work-order-attributes/{id:long}")]
        public async Task<IActionResult> DeleteAttribute(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (await _db.WorkOrderAttributeValues.AnyAsync(v => v.AttributeDefinitionId == id, ct))
                return BadRequest(ApiResponse.Fail("属性已有取值，无法删除", ErrorCodes.InvalidParameter));
            var entity = await _db.WorkOrderAttributeDefinitions.FindAsync(new object[] { id }, ct);
            if (entity == null) return NotFound(ApiResponse.Fail("属性不存在", ErrorCodes.InvalidParameter));
            _db.WorkOrderAttributeDefinitions.Remove(entity);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse.Ok("属性已删除"));
        }

        // ---------- 工单实例 ----------

        [HttpGet]
        public async Task<IActionResult> Search(
            [FromQuery] string? orderNo = null,
            [FromQuery] string? externalId = null,
            [FromQuery] long? typeId = null,
            [FromQuery] string? status = null,
            [FromQuery] long? lineId = null,
            [FromQuery] long? stationId = null,
            [FromQuery] long? deviceId = null,
            [FromQuery] bool? queueEligible = null,
            [FromQuery] bool exactOrderNo = false,
            [FromQuery] bool usePlanOrder = true,
            [FromQuery] int limit = 100,
            [FromQuery] int offset = 0,
            CancellationToken ct = default)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (limit <= 0) limit = 100;
            if (limit > 500) limit = 500;
            if (offset < 0) offset = 0;

            var q = _db.WorkOrders.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(orderNo))
            {
                var ono = orderNo.Trim();
                q = exactOrderNo
                    ? q.Where(w => w.OrderNo == ono)
                    : q.Where(w => w.OrderNo.Contains(ono));
            }
            if (!string.IsNullOrWhiteSpace(externalId))
            {
                var eid = externalId.Trim();
                q = q.Where(w => w.ExternalId == eid);
            }
            if (typeId.HasValue) q = q.Where(w => w.WorkOrderTypeId == typeId.Value);
            if (!string.IsNullOrWhiteSpace(status))
                q = q.Where(w => w.Status == status);
            else
                // 主列表默认不展示已取消；查看已取消请显式传 status=Cancelled
                q = q.Where(w => w.Status != WorkOrderStatus.Cancelled);
            if (lineId.HasValue) q = q.Where(w => w.ProductionLineId == lineId.Value);
            if (stationId.HasValue) q = q.Where(w => w.StationId == stationId.Value);
            if (deviceId.HasValue)
            {
                var stationIds = await _db.Stations.AsNoTracking()
                    .Where(s => s.DeviceConfigId == deviceId.Value)
                    .Select(s => s.Id)
                    .ToListAsync(ct);
                q = q.Where(w => w.StationId != null && stationIds.Contains(w.StationId.Value));
            }
            if (queueEligible.HasValue) q = q.Where(w => w.QueueEligible == queueEligible.Value);

            var total = await q.CountAsync(ct);
            IQueryable<WorkOrder> ordered = usePlanOrder
                ? q.OrderBy(w => w.QueueEligible ? 0 : 1)
                    .ThenBy(w => w.SortOrder ?? int.MaxValue)
                    .ThenBy(w => w.PlannedStart ?? DateTime.MaxValue)
                    .ThenBy(w => w.Id)
                : q.OrderByDescending(w => w.Id);
            var list = await ordered.Skip(offset).Take(limit).ToListAsync(ct);
            // 系统时间字段按 UTC 输出（带 Z）；计划开始/结束保持用户墙钟
            return Ok(ApiResponse<object>.Ok(new
            {
                total,
                items = list.Select(MapWorkOrderListItem).ToList()
            }));
        }

        [HttpGet("by-id/{id:long}")]
        public async Task<IActionResult> GetById(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var wo = await _service.GetByIdAsync(id, ct);
            if (wo == null) return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            var attrs = await _service.GetAttributesAsync(id, ct);
            return Ok(ApiResponse<object>.Ok(new
            {
                wo.Id,
                wo.WorkOrderTypeId,
                workOrderTypeName = wo.WorkOrderType?.Name,
                wo.OrderNo,
                wo.SourceSystem,
                wo.ExternalId,
                wo.Status,
                wo.PlannedQty,
                wo.CompletedQty,
                wo.ProductTypeId,
                wo.ProductionLineId,
                wo.StationId,
                wo.QueueEligible,
                wo.QueueFilterReason,
                wo.SortOrder,
                wo.PlanProfileId,
                wo.PlannedStart,
                wo.PlannedEnd,
                ActualStartAt = DateTimeUtc.AssumeUtc(wo.ActualStartAt),
                ActualEndAt = DateTimeUtc.AssumeUtc(wo.ActualEndAt),
                CreatedAt = DateTimeUtc.AssumeUtc(wo.CreatedAt),
                UpdatedAt = DateTimeUtc.AssumeUtc(wo.UpdatedAt),
                attributes = attrs
            }));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateWorkOrderRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var type = await _db.WorkOrderTypes.AsNoTracking()
                    .FirstOrDefaultAsync(t => t.Id == req.WorkOrderTypeId, ct);
                if (type == null)
                    return BadRequest(ApiResponse.Fail("工单类型不存在", ErrorCodes.WorkOrderTypeNotFound));
                if (!type.Enable)
                    return BadRequest(ApiResponse.Fail("工单类型已禁用，无法创建工单", ErrorCodes.InvalidParameter));

                var wo = await _service.CreateAsync(
                    req.WorkOrderTypeId,
                    req.OrderNo,
                    req.PlannedQty ?? 1,
                    req.ProductTypeId,
                    req.ProductionLineId,
                    req.StationId,
                    req.PlannedStart,
                    req.PlannedEnd,
                    req.Attributes,
                    ct);
                // 勿直接序列化实体：EF 导航（Type↔AttributeDefinitions）会触发 JSON 循环引用 → 500
                return Ok(ApiResponse<object>.Ok(MapWorkOrder(wo), "工单已创建"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建工单失败");
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpdateWorkOrderRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var wo = await _db.WorkOrders.FirstOrDefaultAsync(w => w.Id == id, ct);
            if (wo == null) return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));

            if (!string.IsNullOrWhiteSpace(req.OrderNo)) wo.OrderNo = req.OrderNo.Trim();
            if (req.PlannedQty.HasValue) wo.PlannedQty = req.PlannedQty.Value;
            if (req.CompletedQty.HasValue) wo.CompletedQty = req.CompletedQty.Value;
            if (req.ProductTypeId.HasValue) wo.ProductTypeId = req.ProductTypeId;
            if (req.ProductionLineId.HasValue) wo.ProductionLineId = req.ProductionLineId;
            if (req.StationId.HasValue) wo.StationId = req.StationId;
            if (req.PlannedStart.HasValue) wo.PlannedStart = req.PlannedStart;
            if (req.PlannedEnd.HasValue) wo.PlannedEnd = req.PlannedEnd;
            wo.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);

            if (req.Attributes != null)
                await _service.SetAttributesAsync(id, req.Attributes, ct);

            try { await _plan.RecalculateForWorkOrderAsync(id, ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "更新工单后计划重算失败 Id={Id}", id); }

            return Ok(ApiResponse<object>.Ok(MapWorkOrder(wo), "工单已更新"));
        }

        [HttpPut("{id:long}/status")]
        public async Task<IActionResult> UpdateStatus(long id, [FromBody] UpdateWorkOrderStatusRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (string.IsNullOrWhiteSpace(req.Status))
                return BadRequest(ApiResponse.Fail("状态必填", ErrorCodes.InvalidParameter));
            try
            {
                await _service.UpdateStatusAsync(id, req.Status.Trim(), ct);
                return Ok(ApiResponse.Ok("状态已更新"));
            }
            catch (ArgumentException ex)
            {
                return NotFound(ApiResponse.Fail(ex.Message, ErrorCodes.WorkOrderNotFound));
            }
        }

        /// <summary>开工（可选联动工艺下发）</summary>
        [HttpPost("{id:long}/start")]
        public async Task<IActionResult> Start(long id, [FromBody] WorkStartRequest? req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var result = await _execution.StartAsync(id, req ?? new WorkStartRequest(), ct);
                return Ok(ApiResponse<object>.Ok(new
                {
                    workOrder = MapWorkOrder(result.WorkOrder),
                    result.RecipeDownloadAttempted,
                    result.RecipeDownloadSkipped,
                    result.RecipeSkipReason,
                    recipeDownloadTask = result.RecipeDownloadTask == null ? null : new
                    {
                        result.RecipeDownloadTask.Id,
                        result.RecipeDownloadTask.Status,
                        result.RecipeDownloadTask.Message,
                        result.RecipeDownloadTask.FailureStrategy
                    },
                    result.Message
                }, result.Message));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>报工</summary>
        [HttpPost("{id:long}/report")]
        public async Task<IActionResult> Report(long id, [FromBody] WorkReportRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var result = await _execution.ReportAsync(id, req ?? new WorkReportRequest(), ct);
                return Ok(ApiResponse<object>.Ok(new
                {
                    workOrder = MapWorkOrder(result.WorkOrder),
                    report = MapWorkOrderReport(result.Report),
                    result.Message
                }, result.Message));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>暂停</summary>
        [HttpPost("{id:long}/pause")]
        public async Task<IActionResult> Pause(long id, [FromBody] PauseWorkOrderRequest? req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var wo = await _execution.PauseAsync(id, req?.Operator, ct);
                return Ok(ApiResponse<object>.Ok(MapWorkOrder(wo), "工单已暂停"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>取消开工（Active/Paused → Released，未报工时）</summary>
        [HttpPost("{id:long}/cancel-start")]
        public async Task<IActionResult> CancelStart(long id, [FromBody] PauseWorkOrderRequest? req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var wo = await _execution.CancelStartAsync(id, req?.Operator, ct);
                return Ok(ApiResponse<object>.Ok(MapWorkOrder(wo), "已取消开工，工单回到已发布"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>取消报工（Active/Paused/Completed → Released，清零完成量，回到未开工）</summary>
        [HttpPost("{id:long}/cancel-report")]
        public async Task<IActionResult> CancelReport(long id, [FromBody] CancelReportWorkOrderRequest? req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            try
            {
                var wo = await _execution.CancelReportAsync(id, req?.Operator, req?.Remark, ct);
                return Ok(ApiResponse<object>.Ok(MapWorkOrder(wo), "已取消报工，工单回到未开工（已发布）"));
            }
            catch (KeyNotFoundException)
            {
                return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpGet("{id:long}/reports")]
        public async Task<IActionResult> ListReports(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            if (!await _db.WorkOrders.AnyAsync(w => w.Id == id, ct))
                return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            var list = await _execution.ListReportsAsync(id, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapWorkOrderReport).ToList()));
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var wo = await _db.WorkOrders.FirstOrDefaultAsync(w => w.Id == id, ct);
            if (wo == null) return NotFound(ApiResponse.Fail("工单不存在", ErrorCodes.WorkOrderNotFound));
            var values = _db.WorkOrderAttributeValues.Where(v => v.WorkOrderId == id);
            _db.WorkOrderAttributeValues.RemoveRange(values);
            _db.WorkOrders.Remove(wo);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse.Ok("工单已删除"));
        }

        /// <summary>批量删除工单</summary>
        [HttpPost("batch-delete")]
        public async Task<IActionResult> BatchDelete([FromBody] BatchIdsRequest req, CancellationToken ct)
        {
            if (RejectIfDisabled() is { } r) return r;
            var idList = (req?.Ids ?? new List<long>()).Where(x => x > 0).Distinct().ToList();
            if (idList.Count == 0)
                return BadRequest(ApiResponse.Fail("请选择要删除的工单", ErrorCodes.InvalidParameter));

            var orders = await _db.WorkOrders.Where(w => idList.Contains(w.Id)).ToListAsync(ct);
            if (orders.Count == 0)
                return Ok(ApiResponse<object>.Ok(new { deleted = 0 }, "未找到可删除工单"));

            var orderIds = orders.Select(o => o.Id).ToList();
            var values = _db.WorkOrderAttributeValues.Where(v => orderIds.Contains(v.WorkOrderId));
            _db.WorkOrderAttributeValues.RemoveRange(values);
            _db.WorkOrders.RemoveRange(orders);
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<object>.Ok(new { deleted = orders.Count }, $"已删除 {orders.Count} 条工单"));
        }

        private static object MapWorkOrder(Data.Entities.WorkOrder wo) => new
        {
            wo.Id,
            wo.WorkOrderTypeId,
            wo.OrderNo,
            wo.SourceSystem,
            wo.ExternalId,
            wo.Status,
            wo.PlannedQty,
            wo.CompletedQty,
            wo.ProductTypeId,
            wo.ProductionLineId,
            wo.StationId,
            wo.QueueEligible,
            wo.QueueFilterReason,
            wo.SortOrder,
            wo.PlanProfileId,
            wo.PlannedStart,
            wo.PlannedEnd,
            ActualStartAt = DateTimeUtc.AssumeUtc(wo.ActualStartAt),
            ActualEndAt = DateTimeUtc.AssumeUtc(wo.ActualEndAt),
            CreatedAt = DateTimeUtc.AssumeUtc(wo.CreatedAt),
            UpdatedAt = DateTimeUtc.AssumeUtc(wo.UpdatedAt)
        };

        private static object MapWorkOrderListItem(Data.Entities.WorkOrder wo) => MapWorkOrder(wo);

        private static object? MapWorkOrderReport(WorkOrderReport? report)
        {
            if (report == null) return null;
            return new
            {
                report.Id,
                report.WorkOrderId,
                qty = report.ReportQty,
                reportQty = report.ReportQty,
                report.CompletedQtyAfter,
                report.IsComplete,
                report.Operator,
                report.Remark,
                CreatedAt = DateTimeUtc.AssumeUtc(report.CreatedAt)
            };
        }
    }

    public class PauseWorkOrderRequest
    {
        public string? Operator { get; set; }
    }

    public class CancelReportWorkOrderRequest
    {
        public string? Operator { get; set; }
        public string? Remark { get; set; }
    }

    public class BatchIdsRequest
    {
        public List<long> Ids { get; set; } = new();
    }

    public class UpsertLineRequest
    {
        public string? Code { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public bool? Enable { get; set; }
    }

    public class UpsertStationRequest
    {
        public string? Code { get; set; }
        public string? Name { get; set; }
        public long? DeviceConfigId { get; set; }
        public string? Description { get; set; }
        public bool? Enable { get; set; }
    }

    public class UpsertWorkOrderTypeRequest
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public long? ProductionLineId { get; set; }
        public bool? Enable { get; set; }
    }

    public class UpsertWorkOrderRuntimeSettingsRequest
    {
        /// <summary>Multi | SinglePerLineDevice</summary>
        public string? StartConcurrencyMode { get; set; }
    }

    public class UpsertWorkOrderAttrRequest
    {
        public string? AttributeKey { get; set; }
        public string? AttributeName { get; set; }
        public string? DataType { get; set; }
        public bool? IsRequired { get; set; }
        public int? DisplayOrder { get; set; }
        /// <summary>条件公式 JSON 字符串；传 "" 清空；null 表示更新时不改</summary>
        public string? ComputeRuleJson { get; set; }
    }

    public class CreateWorkOrderRequest
    {
        public long WorkOrderTypeId { get; set; }
        public string OrderNo { get; set; } = string.Empty;
        public decimal? PlannedQty { get; set; }
        public long? ProductTypeId { get; set; }
        public long? ProductionLineId { get; set; }
        public long? StationId { get; set; }
        public DateTime? PlannedStart { get; set; }
        public DateTime? PlannedEnd { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
    }

    public class UpdateWorkOrderRequest
    {
        public string? OrderNo { get; set; }
        public decimal? PlannedQty { get; set; }
        public decimal? CompletedQty { get; set; }
        public long? ProductTypeId { get; set; }
        public long? ProductionLineId { get; set; }
        public long? StationId { get; set; }
        public DateTime? PlannedStart { get; set; }
        public DateTime? PlannedEnd { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
    }

    public class UpdateWorkOrderStatusRequest
    {
        public string Status { get; set; } = string.Empty;
    }
}
