using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Sheets;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.WorkOrder
{
    /// <summary>
    /// 开工 / 报工统一入口（人工、上游、未来规则共用）。
    /// 开工可选联动：按设备范围匹配并下发「工艺参数表」。
    /// </summary>
    public class WorkExecutionService : IWorkExecutionService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IProcessSheetService _processSheets;
        private readonly IWorkOrderManagementService _workOrders;
        private readonly ILogger<WorkExecutionService> _logger;

        public WorkExecutionService(
            IServiceScopeFactory scopeFactory,
            IProcessSheetService processSheets,
            IWorkOrderManagementService workOrders,
            ILogger<WorkExecutionService> logger)
        {
            _scopeFactory = scopeFactory;
            _processSheets = processSheets;
            _workOrders = workOrders;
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

            var downloadAttempted = false;
            var downloadSkipped = false;
            string? skipReason = null;
            string? processSheetMsg = null;

            if (req.DownloadRecipe)
            {
                var attrs = await _workOrders.GetAttributesAsync(workOrderId, ct);
                var deviceScope = string.IsNullOrWhiteSpace(req.DeviceScope) ? null : req.DeviceScope.Trim();

                if (string.IsNullOrWhiteSpace(deviceScope))
                {
                    downloadSkipped = true;
                    skipReason = "未指定设备范围，跳过工艺参数表下发";
                }
                else if (attrs.Count == 0)
                {
                    downloadSkipped = true;
                    skipReason = "无产品/工单属性，跳过工艺参数表下发";
                }
                else
                {
                    downloadAttempted = true;
                    try
                    {
                        var sheet = await _processSheets.DownloadAsync(new ProcessSheetMatchRequest
                        {
                            DeviceName = deviceScope,
                            Attributes = attrs,
                            Operator = req.Operator ?? "work_start",
                            Reason = req.Reason ?? $"WorkOrderStart#{wo.OrderNo}",
                            AllowUnconfiguredAddresses = false
                        }, ct);

                        if (sheet.Success)
                        {
                            processSheetMsg = $"工艺参数表 Sheet#{sheet.Match.SheetId} Row#{sheet.Match.RowId}";
                        }
                        else
                        {
                            skipReason = sheet.Message ?? "未匹配工艺参数表";
                            downloadSkipped = true;
                            if (string.Equals(req.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InvalidOperationException($"工艺下发失败（互锁），工单未开工：{skipReason}");
                            }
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
                        _logger.LogWarning(ex, "开工工艺下发失败(AlarmOnly) WorkOrder={Id}", workOrderId);
                        skipReason = $"工艺下发失败但仍开工：{ex.Message}";
                        downloadSkipped = true;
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
                "【工单开工】Id={Id} OrderNo={OrderNo} DownloadAttempted={Attempted} Sheet={Sheet}",
                wo.Id, wo.OrderNo, downloadAttempted, processSheetMsg);

            var msg = "工单已开工";
            if (!string.IsNullOrEmpty(processSheetMsg))
                msg += $"；{processSheetMsg}";
            else if (downloadSkipped && !string.IsNullOrEmpty(skipReason))
                msg += $"；{skipReason}";

            return new WorkStartResult
            {
                WorkOrder = wo,
                RecipeDownloadAttempted = downloadAttempted,
                RecipeDownloadSkipped = downloadSkipped,
                RecipeSkipReason = skipReason,
                RecipeDownloadTask = null,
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

        public async Task<Data.Entities.WorkOrder> CancelStartAsync(long workOrderId, string? @operator, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new KeyNotFoundException("工单不存在");

            if (wo.Status is not (WorkOrderStatus.Active or WorkOrderStatus.Paused))
                throw new InvalidOperationException($"当前状态 {wo.Status} 不允许取消开工（仅 Active/Paused）");

            if (wo.CompletedQty > 0)
                throw new InvalidOperationException("已有报工数量，不能取消开工（请使用报工完工或变更状态为已取消）");

            var hasReport = await db.WorkOrderReports.AsNoTracking()
                .AnyAsync(r => r.WorkOrderId == wo.Id, ct);
            if (hasReport)
                throw new InvalidOperationException("已有报工记录，不能取消开工");

            wo.Status = WorkOrderStatus.Released;
            wo.ActualStartAt = null;
            wo.ActualEndAt = null;
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("【工单取消开工】Id={Id} OrderNo={OrderNo} Operator={Operator}",
                wo.Id, wo.OrderNo, @operator);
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
