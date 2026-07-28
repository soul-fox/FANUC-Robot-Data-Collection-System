using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Recipe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.WorkOrder
{
    /// <summary>
    /// 开工 / 报工统一入口（人工、上游、未来规则共用）。
    /// 开工可选联动 RecipeDownloadService。
    /// </summary>
    public class WorkExecutionService : IWorkExecutionService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IRecipeDownloadService _recipeDownload;
        private readonly IWorkOrderManagementService _workOrders;
        private readonly ModulesOptions _modules;
        private readonly ILogger<WorkExecutionService> _logger;

        public WorkExecutionService(
            IServiceScopeFactory scopeFactory,
            IRecipeDownloadService recipeDownload,
            IWorkOrderManagementService workOrders,
            IOptions<ModulesOptions> modules,
            ILogger<WorkExecutionService> logger)
        {
            _scopeFactory = scopeFactory;
            _recipeDownload = recipeDownload;
            _workOrders = workOrders;
            _modules = modules.Value;
            _logger = logger;
        }

        public async Task<WorkStartResult> StartAsync(long workOrderId, WorkStartRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new KeyNotFoundException("工单不存在");

            if (wo.Status is not (WorkOrderStatus.Released or WorkOrderStatus.Paused))
                throw new InvalidOperationException($"当前状态 {wo.Status} 不允许开工（仅 Released/Paused）");

            RecipeDownloadTask? downloadTask = null;
            var downloadAttempted = false;
            var downloadSkipped = false;
            string? skipReason = null;

            if (req.DownloadRecipe)
            {
                if (!_modules.Recipe)
                {
                    downloadSkipped = true;
                    skipReason = "工艺模块未启用，已跳过下发";
                }
                else if (!wo.ProductTypeId.HasValue || wo.ProductTypeId.Value <= 0)
                {
                    downloadSkipped = true;
                    skipReason = "工单未指定产品类型，已跳过工艺下发";
                }
                else
                {
                    downloadAttempted = true;
                    var attrs = await _workOrders.GetAttributesAsync(workOrderId, ct);
                    try
                    {
                        downloadTask = await _recipeDownload.DownloadAsync(new RecipeDownloadRequest
                        {
                            ProductTypeId = wo.ProductTypeId,
                            Attributes = attrs,
                            WorkOrderId = wo.Id,
                            TriggerSource = string.IsNullOrWhiteSpace(req.TriggerSource) ? "start" : req.TriggerSource,
                            FailureStrategy = req.FailureStrategy,
                            Operator = req.Operator,
                            Reason = req.Reason ?? $"WorkOrderStart#{wo.OrderNo}"
                        }, ct);

                        var failed = downloadTask.Status is "Failed" or "PartialFailed";
                        if (failed && string.Equals(req.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                $"工艺下发失败（互锁），工单未开工：{downloadTask.Message ?? downloadTask.Status}");
                        }
                    }
                    catch (InvalidOperationException) when (string.Equals(req.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    {
                        throw;
                    }
                    catch (Exception ex) when (string.Equals(req.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning(ex, "开工工艺下发互锁失败 WorkOrder={Id}", workOrderId);
                        throw new InvalidOperationException($"工艺下发异常（互锁），工单未开工：{ex.Message}");
                    }
                    catch (Exception ex)
                    {
                        // AlarmOnly：记录告警语义，仍继续开工
                        _logger.LogWarning(ex, "开工工艺下发失败(AlarmOnly) WorkOrder={Id}", workOrderId);
                        skipReason = $"工艺下发失败但仍开工：{ex.Message}";
                    }
                }
            }
            else
            {
                downloadSkipped = true;
                skipReason = "未请求工艺下发";
            }

            wo.Status = WorkOrderStatus.Active;
            wo.ActualStartAt ??= DateTime.UtcNow;
            wo.ActualEndAt = null;
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation(
                "【工单开工】Id={Id} OrderNo={OrderNo} DownloadAttempted={Attempted} TaskId={TaskId}",
                wo.Id, wo.OrderNo, downloadAttempted, downloadTask?.Id);

            var msg = "工单已开工";
            if (downloadAttempted && downloadTask != null)
                msg += $"；工艺下发 {downloadTask.Status}";
            else if (downloadSkipped && !string.IsNullOrEmpty(skipReason))
                msg += $"；{skipReason}";

            return new WorkStartResult
            {
                WorkOrder = wo,
                RecipeDownloadAttempted = downloadAttempted,
                RecipeDownloadSkipped = downloadSkipped,
                RecipeSkipReason = skipReason,
                RecipeDownloadTask = downloadTask,
                Message = msg
            };
        }

        public async Task<WorkReportResult> ReportAsync(long workOrderId, WorkReportRequest req, CancellationToken ct = default)
        {
            if (req.Qty < 0)
                throw new InvalidOperationException("报工数量不能为负");

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new KeyNotFoundException("工单不存在");

            if (wo.Status is not (WorkOrderStatus.Active or WorkOrderStatus.Paused))
                throw new InvalidOperationException($"当前状态 {wo.Status} 不允许报工（仅 Active/Paused）");

            wo.CompletedQty += req.Qty;
            var shouldComplete = req.Complete || wo.CompletedQty >= wo.PlannedQty;
            if (shouldComplete)
            {
                wo.Status = WorkOrderStatus.Completed;
                wo.ActualEndAt = DateTime.UtcNow;
            }
            else if (wo.Status == WorkOrderStatus.Paused)
            {
                // 报工后恢复为 Active
                wo.Status = WorkOrderStatus.Active;
            }

            wo.UpdatedAt = DateTime.UtcNow;

            var report = new WorkOrderReport
            {
                WorkOrderId = wo.Id,
                ReportQty = req.Qty,
                CompletedQtyAfter = wo.CompletedQty,
                IsComplete = shouldComplete,
                Operator = req.Operator,
                Remark = req.Remark,
                CreatedAt = DateTime.UtcNow
            };
            db.WorkOrderReports.Add(report);
            await db.SaveChangesAsync(ct);

            _logger.LogInformation(
                "【工单报工】Id={Id} Qty={Qty} Completed={Completed}/{Planned} Complete={Complete}",
                wo.Id, req.Qty, wo.CompletedQty, wo.PlannedQty, shouldComplete);

            return new WorkReportResult
            {
                WorkOrder = wo,
                Report = report,
                Message = shouldComplete ? "报工成功，工单已完工" : "报工成功"
            };
        }

        public async Task<Data.Entities.WorkOrder> PauseAsync(long workOrderId, string? @operator, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new KeyNotFoundException("工单不存在");
            if (wo.Status != WorkOrderStatus.Active)
                throw new InvalidOperationException($"当前状态 {wo.Status} 不允许暂停（仅 Active）");
            wo.Status = WorkOrderStatus.Paused;
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("【工单暂停】Id={Id} Operator={Operator}", wo.Id, @operator);
            return wo;
        }

        public async Task<List<WorkOrderReport>> ListReportsAsync(long workOrderId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.WorkOrderReports.AsNoTracking()
                .Where(r => r.WorkOrderId == workOrderId)
                .OrderByDescending(r => r.Id)
                .ToListAsync(ct);
        }
    }
}
