using FanucDataCollector.Data;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.WorkOrder
{
    public class WorkOrderQueueCleanupService : IWorkOrderQueueCleanupService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkOrderQueueCleanupService> _logger;

        public WorkOrderQueueCleanupService(
            IServiceScopeFactory scopeFactory,
            ILogger<WorkOrderQueueCleanupService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<int> CancelUnstartedAsync(
            long? productionLineId,
            long? stationId,
            IReadOnlyCollection<long> keepWorkOrderIds,
            string? @operator,
            string reason,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var keep = keepWorkOrderIds?
                .Where(id => id > 0)
                .Distinct()
                .ToHashSet()
                ?? new HashSet<long>();

            var scopes = new List<(long? LineId, long? StationId)>();
            if ((stationId.HasValue && stationId.Value > 0) || (productionLineId.HasValue && productionLineId.Value > 0))
            {
                scopes.Add((
                    productionLineId.HasValue && productionLineId.Value > 0 ? productionLineId : null,
                    stationId.HasValue && stationId.Value > 0 ? stationId : null));
            }
            else if (keep.Count > 0)
            {
                var keepRows = await db.WorkOrders.AsNoTracking()
                    .Where(w => keep.Contains(w.Id))
                    .Select(w => new { w.ProductionLineId, w.StationId })
                    .ToListAsync(ct);
                scopes.AddRange(
                    keepRows
                        .Select(r => (
                            r.ProductionLineId.HasValue && r.ProductionLineId.Value > 0 ? r.ProductionLineId : (long?)null,
                            r.StationId.HasValue && r.StationId.Value > 0 ? r.StationId : (long?)null))
                        .Where(s => s.Item1.HasValue || s.Item2.HasValue)
                        .Distinct());
            }

            if (scopes.Count == 0)
            {
                _logger.LogWarning(
                    "【队列清理】跳过：无产线/工位范围 Operator={Op} Reason={Reason}",
                    @operator, reason);
                return 0;
            }

            var cancelled = 0;
            var now = DateTime.UtcNow;
            foreach (var (lineId, stId) in scopes)
            {
                var q = db.WorkOrders.Where(w =>
                    w.Status == WorkOrderStatus.Released &&
                    w.CompletedQty <= 0);

                if (stId.HasValue)
                    q = q.Where(w => w.StationId == stId.Value);
                else if (lineId.HasValue)
                    q = q.Where(w => w.ProductionLineId == lineId.Value);
                else
                    continue;

                if (keep.Count > 0)
                    q = q.Where(w => !keep.Contains(w.Id));

                var victims = await q.ToListAsync(ct);
                foreach (var wo in victims)
                {
                    wo.Status = WorkOrderStatus.Cancelled;
                    wo.UpdatedAt = now;
                    cancelled++;
                }
            }

            if (cancelled > 0)
                await db.SaveChangesAsync(ct);

            _logger.LogInformation(
                "【队列清理】作废未开工 {Count} 条 Operator={Op} Reason={Reason} Keep={Keep}",
                cancelled, @operator ?? "system", reason, keep.Count);

            return cancelled;
        }
    }
}
