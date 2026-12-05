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

            var wo = await db.WorkOrders
                    .Include(w => w.Station)
                    .FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new KeyNotFoundException("工单不存在");

            if (wo.Status is not (WorkOrderStatus.Released or WorkOrderStatus.Paused))
                throw new InvalidOperationException($"当前状态 {wo.Status} 不允许开工（仅 Released/Paused）");

            await EnsureStartConcurrencyAllowedAsync(db, wo, ct);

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
                throw new InvalidOperationException("已有报工数量，不能取消开工（请使用「取消报工」回退到未开工）");

            var hasReport = await db.WorkOrderReports.AsNoTracking()
                .AnyAsync(r => r.WorkOrderId == wo.Id, ct);
            if (hasReport)
                throw new InvalidOperationException("已有报工记录，不能取消开工（请使用「取消报工」回退到未开工）");

            wo.Status = WorkOrderStatus.Released;
            wo.ActualStartAt = null;
            wo.ActualEndAt = null;
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("【工单取消开工】Id={Id} OrderNo={OrderNo} Operator={Operator}",
                wo.Id, wo.OrderNo, @operator);
            return wo;
        }

        public async Task<Data.Entities.WorkOrder> CancelReportAsync(
            long workOrderId,
            string? @operator,
            string? remark = null,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == workOrderId, ct)
                ?? throw new KeyNotFoundException("工单不存在");

            if (wo.Status is not (WorkOrderStatus.Active or WorkOrderStatus.Paused or WorkOrderStatus.Completed))
                throw new InvalidOperationException(
                    $"当前状态 {wo.Status} 不允许取消报工（仅 Active/Paused/Completed）");

            var prevStatus = wo.Status;
            var prevQty = wo.CompletedQty;
            var reports = await db.WorkOrderReports.Where(r => r.WorkOrderId == wo.Id).ToListAsync(ct);
            var removedReports = reports.Count;
            if (reports.Count > 0)
                db.WorkOrderReports.RemoveRange(reports);

            // 留一条审计痕迹：数量为 0 的「取消报工」记录（可选备注）
            db.WorkOrderReports.Add(new WorkOrderReport
            {
                WorkOrderId = wo.Id,
                ReportQty = 0,
                CompletedQtyAfter = 0,
                IsComplete = false,
                Operator = @operator,
                Remark = string.IsNullOrWhiteSpace(remark)
                    ? $"取消报工：{prevStatus} → Released，原完成量 {prevQty}，清除报工记录 {removedReports} 条"
                    : remark.Trim(),
                CreatedAt = DateTime.UtcNow
            });

            wo.CompletedQty = 0;
            wo.Status = WorkOrderStatus.Released;
            wo.ActualStartAt = null;
            wo.ActualEndAt = null;
            wo.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation(
                "【工单取消报工】Id={Id} OrderNo={OrderNo} From={From} PrevQty={Qty} ClearedReports={N} Operator={Operator}",
                wo.Id, wo.OrderNo, prevStatus, prevQty, removedReports, @operator);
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

        /// <summary>
        /// SinglePerLineDevice：同一产线 + 同一设备（工位关联设备）仅允许一条 Active。
        /// 不同产线或不同设备可同时开工；无产线/设备信息时不做限制。
        /// </summary>
        private static async Task EnsureStartConcurrencyAllowedAsync(
            DeviceCollectionDbContext db,
            Data.Entities.WorkOrder wo,
            CancellationToken ct)
        {
            var mode = await ResolveStartConcurrencyModeAsync(db, ct);
            if (!string.Equals(mode, "SinglePerLineDevice", StringComparison.OrdinalIgnoreCase))
                return;

            if (wo.ProductionLineId is not > 0)
                return;

            var deviceId = wo.Station?.DeviceConfigId;
            if (deviceId is not > 0 && wo.StationId is > 0)
            {
                deviceId = await db.Stations.AsNoTracking()
                    .Where(s => s.Id == wo.StationId)
                    .Select(s => s.DeviceConfigId)
                    .FirstOrDefaultAsync(ct);
            }

            if (deviceId is not > 0)
            {
                // 无关联设备时退化为同产线同工位
                if (wo.StationId is not > 0) return;
                var sameStation = await db.WorkOrders.AsNoTracking()
                    .Where(w =>
                        w.Id != wo.Id
                        && w.Status == WorkOrderStatus.Active
                        && w.ProductionLineId == wo.ProductionLineId
                        && w.StationId == wo.StationId)
                    .Select(w => new { w.OrderNo })
                    .FirstOrDefaultAsync(ct);
                if (sameStation != null)
                {
                    throw new InvalidOperationException(
                        $"同产线同工位已有开工工单「{sameStation.OrderNo}」，请先报工或取消开工后再试");
                }
                return;
            }

            var conflict = await (
                from w in db.WorkOrders.AsNoTracking()
                join s in db.Stations.AsNoTracking() on w.StationId equals s.Id
                where w.Id != wo.Id
                      && w.Status == WorkOrderStatus.Active
                      && w.ProductionLineId == wo.ProductionLineId
                      && s.DeviceConfigId == deviceId
                select w.OrderNo
            ).FirstOrDefaultAsync(ct);

            if (!string.IsNullOrEmpty(conflict))
            {
                throw new InvalidOperationException(
                    $"同产线同设备已有开工工单「{conflict}」，请先报工或取消开工后再试");
            }
        }

        private static async Task<string> ResolveStartConcurrencyModeAsync(
            DeviceCollectionDbContext db,
            CancellationToken ct)
        {
            var setting = await db.WorkOrderRuntimeSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == 1, ct);
            var mode = setting?.StartConcurrencyMode?.Trim();
            if (string.IsNullOrWhiteSpace(mode))
                return "SinglePerLineDevice";
            return mode;
        }
    }
}
