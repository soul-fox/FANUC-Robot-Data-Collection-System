using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace FanucDataCollector.Services.Upstream
{
    public class WorkOrderReceiveService : IWorkOrderReceiveService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkOrderReceiveService> _logger;

        public WorkOrderReceiveService(
            IServiceScopeFactory scopeFactory,
            ILogger<WorkOrderReceiveService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<WorkOrderReceiveResult> ReceiveAsync(WorkOrderReceiveRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var modules = scope.ServiceProvider.GetRequiredService<IOptions<ModulesOptions>>().Value;
            if (!modules.Upstream || !modules.WorkOrder)
            {
                return Fail(req, "Upstream/WorkOrder 模块未启用");
            }

            if (string.IsNullOrWhiteSpace(req.OrderNo))
                return Fail(req, "工单号不能为空");
            if (req.WorkOrderTypeId <= 0)
                return Fail(req, "工单类型无效");

            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();
            var source = string.IsNullOrWhiteSpace(req.SourceSystem) ? "Upstream" : req.SourceSystem.Trim();
            var orderNo = req.OrderNo.Trim();
            var requestJson = JsonSerializer.Serialize(req, JsonOptions);

            try
            {
                var existing = await FindExistingAsync(
                    db, source, req.ExternalId, orderNo, req.StationId, ct);
                string action;
                Data.Entities.WorkOrder wo;

                if (existing == null)
                {
                    wo = await CreateNewAsync(db, req, source, orderNo, ct);
                    // 始终走属性写入（可空），以触发工单类型上的条件公式计算
                    await workOrders.SetAttributesAsync(
                        wo.Id, req.Attributes ?? new Dictionary<string, string>(), ct);
                    await SaveProductAttributesAsync(db, wo.Id, req.ProductAttributes, ct);
                    action = "Created";
                }
                else if (!req.UpdateIfExists)
                {
                    return await WriteLogAsync(db, req, source, orderNo, existing.Id, "Skipped", true,
                        "工单已存在且 UpdateIfExists=false", null, requestJson, ct);
                }
                else
                {
                    if (existing.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
                    {
                        return await WriteLogAsync(db, req, source, orderNo, existing.Id, "Skipped", true,
                            $"工单状态为 {existing.Status}，跳过更新", null, requestJson, ct);
                    }

                    wo = await UpdateExistingAsync(db, existing, req, source, ct);
                    // 始终走属性写入（可空），以触发工单类型上的条件公式计算
                    await workOrders.SetAttributesAsync(
                        wo.Id, req.Attributes ?? new Dictionary<string, string>(), ct);
                    await SaveProductAttributesAsync(db, wo.Id, req.ProductAttributes, ct);
                    action = "Updated";
                }

                long? recipeTaskId = null;
                var messages = new List<string> { $"{action} OK" };

                if (req.AutoStart)
                {
                    var execution = scope.ServiceProvider.GetRequiredService<IWorkExecutionService>();
                    var start = await execution.StartAsync(wo.Id, new WorkStartRequest
                    {
                        DownloadRecipe = req.AutoDownloadRecipe,
                        DeviceScope = string.IsNullOrWhiteSpace(req.DeviceScope) ? null : req.DeviceScope.Trim(),
                        FailureStrategy = string.IsNullOrWhiteSpace(req.FailureStrategy) ? "AlarmOnly" : req.FailureStrategy,
                        Operator = req.Operator ?? "upstream",
                        Reason = $"upstream receive {orderNo}",
                        TriggerSource = "upstream"
                    }, ct);
                    recipeTaskId = start.RecipeDownloadTask?.Id;
                    messages.Add(start.Message);
                }
                else if (req.AutoDownloadRecipe)
                {
                    var deviceScope = string.IsNullOrWhiteSpace(req.DeviceScope) ? null : req.DeviceScope.Trim();
                    if (string.IsNullOrWhiteSpace(deviceScope))
                    {
                        messages.Add("自动下发需 deviceScope；产线多设备请改用 receive-via-intake");
                    }
                    else
                    {
                        var attrs = req.Attributes ?? await workOrders.GetAttributesAsync(wo.Id, ct);
                        var sheets = scope.ServiceProvider.GetRequiredService<IProcessSheetService>();
                        var sheet = await sheets.DownloadAsync(new ProcessSheetMatchRequest
                        {
                            DeviceName = deviceScope,
                            Attributes = attrs,
                            Operator = req.Operator ?? "upstream",
                            Reason = $"upstream receive {orderNo}",
                            AllowUnconfiguredAddresses = false
                        }, ct);
                        if (sheet.Success)
                            messages.Add($"工艺参数表下发成功 Sheet#{sheet.Match.SheetId} Row#{sheet.Match.RowId}");
                        else
                            messages.Add(sheet.Message ?? "未匹配工艺参数表");
                    }
                }

                var result = await WriteLogAsync(db, req, source, orderNo, wo.Id, action, true,
                    string.Join("; ", messages), recipeTaskId, requestJson, ct);

                try
                {
                    var plan = scope.ServiceProvider.GetRequiredService<IWorkOrderPlanService>();
                    await plan.RecalculateForWorkOrderAsync(wo.Id, ct);
                }
                catch (Exception planEx)
                {
                    _logger.LogWarning(planEx, "【上游收单】计划重算失败 WoId={Id}", wo.Id);
                }

                _logger.LogInformation(
                    "【上游收单】{Action} OrderNo={OrderNo} WoId={Id} RecipeTask={Task}",
                    action, orderNo, wo.Id, recipeTaskId);

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "【上游收单】失败 OrderNo={OrderNo}", orderNo);
                return await WriteLogAsync(db, req, source, orderNo, null, "Failed", false,
                    FormatSaveError(ex), null, requestJson, ct);
            }
        }

        /// <summary>EF 外层文案无信息，展开 InnerException / DbUpdate 明细便于导入排错。</summary>
        internal static string FormatSaveError(Exception ex)
        {
            if (ex is DbUpdateException dbEx)
            {
                var inner = dbEx.InnerException?.Message ?? dbEx.Message;
                return $"保存失败: {inner}";
            }

            var deepest = ex;
            while (deepest.InnerException != null)
                deepest = deepest.InnerException;
            if (!ReferenceEquals(deepest, ex) && !string.IsNullOrWhiteSpace(deepest.Message))
                return $"{ex.Message} → {deepest.Message}";
            return ex.Message;
        }

        public async Task<WorkOrderReceiveBatchResult> ReceiveBatchAsync(
            WorkOrderReceiveBatchRequest req, CancellationToken ct = default)
        {
            var batchId = string.IsNullOrWhiteSpace(req.BatchId)
                ? Guid.NewGuid().ToString("N")
                : req.BatchId.Trim();
            var results = new List<WorkOrderReceiveResult>();

            foreach (var item in req.Items ?? new List<WorkOrderReceiveRequest>())
            {
                item.BatchId = batchId;
                if (string.IsNullOrWhiteSpace(item.SourceSystem))
                    item.SourceSystem = req.SourceSystem;
                item.AutoDownloadRecipe = item.AutoDownloadRecipe || req.AutoDownloadRecipe;
                item.AutoStart = item.AutoStart || req.AutoStart;
                if (string.IsNullOrWhiteSpace(item.FailureStrategy))
                    item.FailureStrategy = req.FailureStrategy;
                if (string.IsNullOrWhiteSpace(item.Operator))
                    item.Operator = req.Operator;
                item.UpdateIfExists = req.UpdateIfExists;

                results.Add(await ReceiveAsync(item, ct));
            }

            return new WorkOrderReceiveBatchResult
            {
                BatchId = batchId,
                Total = results.Count,
                Succeeded = results.Count(r => r.Success),
                Failed = results.Count(r => !r.Success),
                Results = results
            };
        }

        public async Task<(int total, List<WorkOrderReceiveLog> items)> ListLogsAsync(
            int limit, int offset, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            limit = Math.Clamp(limit, 1, 200);
            offset = Math.Max(0, offset);
            var q = db.WorkOrderReceiveLogs.AsNoTracking().OrderByDescending(x => x.Id);
            var total = await q.CountAsync(ct);
            var items = await q.Skip(offset).Take(limit).ToListAsync(ct);
            return (total, items);
        }

        private static async Task SaveProductAttributesAsync(
            DeviceCollectionDbContext db,
            long workOrderId,
            Dictionary<string, string>? productAttributes,
            CancellationToken ct)
        {
            if (productAttributes == null || productAttributes.Count == 0) return;
            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct);
            if (wo == null) return;
            wo.ProductAttributesJson = JsonSerializer.Serialize(productAttributes, JsonOptions);
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        private static async Task<Data.Entities.WorkOrder?> FindExistingAsync(
            DeviceCollectionDbContext db,
            string source,
            string? externalId,
            string orderNo,
            long? stationId,
            CancellationToken ct)
        {
            // DeviceSignal：ExternalId 常存业务单号，同产线多设备会撞；优先按全局唯一的 OrderNo 命中
            if (string.Equals(source, "DeviceSignal", StringComparison.OrdinalIgnoreCase))
            {
                var byOrder = await db.WorkOrders.FirstOrDefaultAsync(w => w.OrderNo == orderNo, ct);
                if (byOrder != null) return byOrder;

                if (stationId is > 0 && !string.IsNullOrWhiteSpace(externalId))
                {
                    return await db.WorkOrders.FirstOrDefaultAsync(
                        w => w.SourceSystem == source
                             && w.ExternalId == externalId.Trim()
                             && w.StationId == stationId.Value,
                        ct);
                }

                return null;
            }

            if (!string.IsNullOrWhiteSpace(externalId))
            {
                var byExt = await db.WorkOrders.FirstOrDefaultAsync(
                    w => w.SourceSystem == source && w.ExternalId == externalId.Trim(), ct);
                if (byExt != null) return byExt;
            }

            return await db.WorkOrders.FirstOrDefaultAsync(w => w.OrderNo == orderNo, ct);
        }

        private static async Task<Data.Entities.WorkOrder> CreateNewAsync(
            DeviceCollectionDbContext db,
            WorkOrderReceiveRequest req,
            string source,
            string orderNo,
            CancellationToken ct)
        {
            var type = await db.WorkOrderTypes
                .FirstOrDefaultAsync(t => t.Id == req.WorkOrderTypeId, ct)
                ?? throw new ArgumentException($"工单类型不存在: {req.WorkOrderTypeId}");

            var entity = new Data.Entities.WorkOrder
            {
                WorkOrderTypeId = req.WorkOrderTypeId,
                OrderNo = orderNo,
                SourceSystem = source,
                ExternalId = string.IsNullOrWhiteSpace(req.ExternalId) ? null : req.ExternalId.Trim(),
                Status = WorkOrderStatus.Released,
                PlannedQty = req.PlannedQty <= 0 ? 1 : req.PlannedQty,
                CompletedQty = 0,
                ProductTypeId = req.ProductTypeId,
                ProductionLineId = req.ProductionLineId ?? type.ProductionLineId,
                StationId = req.StationId,
                PlannedStart = req.PlannedStart,
                PlannedEnd = req.PlannedEnd,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            await db.WorkOrders.AddAsync(entity, ct);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        private static async Task<Data.Entities.WorkOrder> UpdateExistingAsync(
            DeviceCollectionDbContext db,
            Data.Entities.WorkOrder existing,
            WorkOrderReceiveRequest req,
            string source,
            CancellationToken ct)
        {
            existing.WorkOrderTypeId = req.WorkOrderTypeId > 0 ? req.WorkOrderTypeId : existing.WorkOrderTypeId;
            existing.SourceSystem = source;
            if (!string.IsNullOrWhiteSpace(req.ExternalId))
                existing.ExternalId = req.ExternalId.Trim();
            if (req.PlannedQty > 0)
                existing.PlannedQty = req.PlannedQty;
            if (req.ProductTypeId.HasValue)
                existing.ProductTypeId = req.ProductTypeId;
            if (req.ProductionLineId.HasValue)
                existing.ProductionLineId = req.ProductionLineId;
            if (req.StationId.HasValue)
                existing.StationId = req.StationId;
            if (req.PlannedStart.HasValue)
                existing.PlannedStart = req.PlannedStart;
            if (req.PlannedEnd.HasValue)
                existing.PlannedEnd = req.PlannedEnd;
            existing.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return existing;
        }

        private static WorkOrderReceiveResult Fail(WorkOrderReceiveRequest req, string message) => new()
        {
            Success = false,
            Action = "Failed",
            OrderNo = req.OrderNo,
            Message = message
        };

        private static async Task<WorkOrderReceiveResult> WriteLogAsync(
            DeviceCollectionDbContext db,
            WorkOrderReceiveRequest req,
            string source,
            string orderNo,
            long? workOrderId,
            string action,
            bool success,
            string message,
            long? recipeTaskId,
            string? requestJson,
            CancellationToken ct)
        {
            var log = new WorkOrderReceiveLog
            {
                BatchId = req.BatchId,
                SourceSystem = source,
                ExternalId = req.ExternalId,
                OrderNo = orderNo,
                WorkOrderId = workOrderId,
                Action = action,
                AutoDownloadRecipe = req.AutoDownloadRecipe,
                AutoStart = req.AutoStart,
                RecipeTaskId = recipeTaskId,
                Success = success,
                Message = message.Length > 500 ? message[..500] : message,
                RequestJson = requestJson,
                Operator = req.Operator ?? "upstream",
                CreatedAt = DateTime.UtcNow
            };
            await db.WorkOrderReceiveLogs.AddAsync(log, ct);
            await db.SaveChangesAsync(ct);

            return new WorkOrderReceiveResult
            {
                Success = success,
                Action = action,
                WorkOrderId = workOrderId,
                OrderNo = orderNo,
                RecipeTaskId = recipeTaskId,
                Message = message,
                LogId = log.Id
            };
        }
    }
}
