using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.WorkOrder
{
    public class WorkOrderManagementService : IWorkOrderManagementService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkOrderManagementService> _logger;

        public WorkOrderManagementService(
            IServiceScopeFactory scopeFactory,
            ILogger<WorkOrderManagementService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<Data.Entities.WorkOrder> CreateAsync(
            long workOrderTypeId,
            string orderNo,
            decimal plannedQty,
            long? productTypeId,
            long? productionLineId,
            long? stationId,
            DateTime? plannedStart,
            DateTime? plannedEnd,
            Dictionary<string, string>? attributes,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(orderNo))
                throw new ArgumentException("工单号不能为空");

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var type = await db.WorkOrderTypes
                .Include(t => t.AttributeDefinitions)
                .FirstOrDefaultAsync(t => t.Id == workOrderTypeId, ct)
                ?? throw new ArgumentException($"工单类型不存在: {workOrderTypeId}");

            var exists = await db.WorkOrders.AnyAsync(w => w.OrderNo == orderNo.Trim(), ct);
            if (exists)
                throw new InvalidOperationException($"工单号已存在: {orderNo}");

            var entity = new Data.Entities.WorkOrder
            {
                WorkOrderTypeId = workOrderTypeId,
                OrderNo = orderNo.Trim(),
                Status = WorkOrderStatus.Released,
                PlannedQty = plannedQty <= 0 ? 1 : plannedQty,
                CompletedQty = 0,
                ProductTypeId = productTypeId,
                ProductionLineId = productionLineId ?? type.ProductionLineId,
                StationId = stationId,
                PlannedStart = plannedStart,
                PlannedEnd = plannedEnd,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            await db.WorkOrders.AddAsync(entity, ct);
            await db.SaveChangesAsync(ct);

            // 即使入站属性为空也走一遍，以便条件公式在可计算时落库
            await SetAttributesInternalAsync(
                db, entity.Id, type, attributes ?? new Dictionary<string, string>(), ct);

            _logger.LogInformation("【工单创建】Id={Id}, OrderNo={OrderNo}, Type={Type}",
                entity.Id, entity.OrderNo, type.Name);

            try
            {
                var plan = scope.ServiceProvider.GetRequiredService<IWorkOrderPlanService>();
                await plan.RecalculateForWorkOrderAsync(entity.Id, ct);
            }
            catch (Exception planEx)
            {
                _logger.LogWarning(planEx, "【工单创建】计划重算失败 Id={Id}", entity.Id);
            }

            // 断开导航，避免调用方序列化时 Type↔AttributeDefinitions 循环引用
            entity.WorkOrderType = null!;
            entity.AttributeValues = new List<WorkOrderAttributeValue>();
            return entity;
        }

        public async Task<Data.Entities.WorkOrder?> GetByIdAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.WorkOrders
                .Include(w => w.WorkOrderType)
                .Include(w => w.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                .FirstOrDefaultAsync(w => w.Id == id, ct);
        }

        public async Task<Dictionary<string, string>> GetAttributesAsync(long workOrderId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var values = await db.WorkOrderAttributeValues
                .Include(v => v.AttributeDefinition)
                .Where(v => v.WorkOrderId == workOrderId)
                .ToListAsync(ct);

            // 工单属性打底，再叠产品侧属性（同键产品侧覆盖，便于混用导入）
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            var wo = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workOrderId, ct);
            if (!string.IsNullOrWhiteSpace(wo?.ProductAttributesJson))
            {
                try
                {
                    var productBag = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                        wo!.ProductAttributesJson!,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = false });
                    if (productBag != null)
                    {
                        foreach (var kv in productBag)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key))
                                dict[kv.Key] = kv.Value ?? "";
                        }
                    }
                }
                catch
                {
                    // ignore bad json
                }
            }

            foreach (var v in values.Where(x => x.AttributeDefinition != null))
                dict[v.AttributeDefinition.AttributeKey] = v.AttributeValue ?? "";

            return dict;
        }

        public async Task SetAttributesAsync(long workOrderId, Dictionary<string, string> attributes, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders
                .Include(w => w.WorkOrderType).ThenInclude(t => t!.AttributeDefinitions)
                .FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new ArgumentException($"工单不存在: {workOrderId}");

            await SetAttributesInternalAsync(db, workOrderId, wo.WorkOrderType, attributes, ct);
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        public async Task UpdateStatusAsync(long workOrderId, string status, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new ArgumentException($"工单不存在: {workOrderId}");
            wo.Status = status;
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        private async Task SetAttributesInternalAsync(
            DeviceCollectionDbContext db,
            long workOrderId,
            WorkOrderType type,
            Dictionary<string, string> attributes,
            CancellationToken ct)
        {
            // 始终从库加载属性定义（含 compute_rule_json），避免导航集合为空时漏算
            var defs = await db.WorkOrderAttributeDefinitions
                .Where(d => d.WorkOrderTypeId == type.Id)
                .OrderBy(d => d.DisplayOrder).ThenBy(d => d.Id)
                .ToListAsync(ct);

            // 适配键区分大小写（与工单类型页约定一致）
            var defMap = defs.ToDictionary(d => d.AttributeKey, d => d, StringComparer.Ordinal);
            var existing = await db.WorkOrderAttributeValues
                .Include(v => v.AttributeDefinition)
                .Where(v => v.WorkOrderId == workOrderId)
                .ToListAsync(ct);
            var existingByDef = existing.ToDictionary(v => v.AttributeDefinitionId);

            var existingByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var v in existing)
            {
                var k = v.AttributeDefinition?.AttributeKey;
                if (!string.IsNullOrEmpty(k))
                    existingByKey[k] = v.AttributeValue ?? "";
            }

            // 条件公式：合并已有+入站后求值；不满足条件的计算属性不写入（保持原值）
            if (defs.Count == 0)
            {
                _logger.LogWarning(
                    "【工单属性】工单类型无属性定义 TypeId={TypeId} Type={Name}，无法计算",
                    type.Id, type.Name);
            }
            else if (defs.Any(d => !string.IsNullOrWhiteSpace(d.ComputeRuleJson)))
            {
                _logger.LogDebug(
                    "【工单属性】准备条件计算 TypeId={TypeId} Defs={DefCount} Rules={RuleCount} Inbound={InboundCount}",
                    type.Id,
                    defs.Count,
                    defs.Count(d => !string.IsNullOrWhiteSpace(d.ComputeRuleJson)),
                    attributes.Count);
            }

            var toWrite = WorkOrderAttributeCompute.Apply(defs, existingByKey, attributes, _logger);

            foreach (var (key, value) in toWrite)
            {
                if (!defMap.TryGetValue(key, out var def))
                {
                    var canon = WorkOrderAttributeCompute.ResolveCanonicalKey(key, defs);
                    if (canon != null && defMap.TryGetValue(canon, out def))
                    {
                        _logger.LogWarning(
                            "【工单属性】属性键大小写不一致，已按类型键写入 MappedKey={MappedKey} TypeKey={TypeKey}",
                            key, def.AttributeKey);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "【工单属性】未知属性键已跳过 Key={Key}（请核对映射「系统目标」是否等于工单类型适配键 attributeKey）",
                            key);
                        continue;
                    }
                }

                if (existingByDef.TryGetValue(def.Id, out var row))
                {
                    row.AttributeValue = value;
                }
                else
                {
                    await db.WorkOrderAttributeValues.AddAsync(new WorkOrderAttributeValue
                    {
                        WorkOrderId = workOrderId,
                        AttributeDefinitionId = def.Id,
                        AttributeValue = value,
                        CreatedAt = DateTime.UtcNow
                    }, ct);
                }
            }

            await db.SaveChangesAsync(ct);
        }
    }
}
