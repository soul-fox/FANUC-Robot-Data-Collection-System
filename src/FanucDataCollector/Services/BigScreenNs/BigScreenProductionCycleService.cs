using System.Globalization;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    public interface IBigScreenProductionCycleService
    {
        Task<List<BigScreenProductionCycle>> ListAsync(
            string screenId, string widgetId, DateTime? from, DateTime? to, int limit, CancellationToken ct = default);
        Task<object> AggregateAsync(
            string screenId, string widgetId, string period, DateTime? from, DateTime? to, CancellationToken ct = default);
        Task DeleteAsync(
            long id,
            string? screenId = null,
            string? widgetId = null,
            string? metricKind = null,
            CancellationToken ct = default);
    }

    public class BigScreenProductionCycleService : IBigScreenProductionCycleService
    {
        private readonly DeviceCollectionDbContext _db;
        private readonly IProductionStatService _stats;
        public BigScreenProductionCycleService(DeviceCollectionDbContext db, IProductionStatService stats)
        {
            _db = db;
            _stats = stats;
        }

        public Task<List<BigScreenProductionCycle>> ListAsync(
            string screenId, string widgetId, DateTime? from, DateTime? to, int limit, CancellationToken ct = default)
        {
            var sid = (screenId ?? "").Trim();
            var wid = (widgetId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sid)) throw new ArgumentException("screenId 必填");
            if (string.IsNullOrWhiteSpace(wid)) throw new ArgumentException("widgetId 必填");
            var take = Math.Clamp(limit <= 0 ? 200 : limit, 1, 2000);
            var q = _db.BigScreenProductionCycles.AsNoTracking()
                .Where(x => (x.ScreenId == sid || x.ScreenCode == sid) && x.WidgetId == wid);
            if (from.HasValue) q = q.Where(x => x.StartAt >= from.Value);
            if (to.HasValue)
            {
                var t = to.Value;
                if (t.TimeOfDay == TimeSpan.Zero) t = t.AddDays(1);
                q = q.Where(x => x.StartAt < t);
            }
            return q.OrderByDescending(x => x.StartAt).Take(take).ToListAsync(ct);
        }

        public async Task<object> AggregateAsync(
            string screenId, string widgetId, string period, DateTime? from, DateTime? to, CancellationToken ct = default)
        {
            var toD = (to ?? DateTime.Today).Date.AddDays(1);
            var fromD = (from ?? RangeStart(period, DateTime.Today)).Date;
            var list = await ListAsync(screenId, widgetId, fromD, toD, 2000, ct);
            var closed = list.Where(x => x.Status == "closed" || x.EndAt != null).ToList();
            if (closed.Count == 0)
            {
                return new
                {
                    totals = new { qty = 0m, count = 0, cycleAvg = (decimal?)null },
                    byProduct = Array.Empty<object>(),
                    byPeriod = Array.Empty<object>()
                };
            }

            decimal SumQty(IEnumerable<BigScreenProductionCycle> xs) => xs.Sum(x => x.Qty);
            decimal? AvgCycle(IEnumerable<BigScreenProductionCycle> xs)
            {
                var arr = xs.Where(x => x.CycleSec != null).Select(x => x.CycleSec!.Value).ToList();
                return arr.Count == 0 ? null : Math.Round(arr.Average(), 3);
            }

            var byProduct = closed
                .GroupBy(x => string.IsNullOrWhiteSpace(x.ProductType) ? "(未分类)" : x.ProductType)
                .Select(g => new
                {
                    productType = g.Key,
                    qty = SumQty(g),
                    count = g.Count(),
                    cycleAvg = AvgCycle(g)
                })
                .OrderByDescending(x => x.qty)
                .ToList();

            var byPeriod = closed
                .GroupBy(x => new { Label = PeriodLabel(x.StartAt, period), Product = string.IsNullOrWhiteSpace(x.ProductType) ? "(未分类)" : x.ProductType })
                .Select(g => new
                {
                    periodLabel = g.Key.Label,
                    productType = g.Key.Product,
                    qty = SumQty(g),
                    count = g.Count(),
                    cycleAvg = AvgCycle(g),
                    fromDate = g.Min(x => x.StartAt),
                    toDate = g.Max(x => x.StartAt)
                })
                .OrderBy(x => x.fromDate)
                .ThenBy(x => x.productType)
                .ToList();

            return new
            {
                totals = new
                {
                    qty = SumQty(closed),
                    count = closed.Count,
                    cycleAvg = AvgCycle(closed)
                },
                byProduct,
                byPeriod
            };
        }

        public async Task DeleteAsync(
            long id,
            string? screenId = null,
            string? widgetId = null,
            string? metricKind = null,
            CancellationToken ct = default)
        {
            var entity = await _db.BigScreenProductionCycles.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("产量记录不存在");
            if (!string.IsNullOrWhiteSpace(screenId))
            {
                var sid = screenId.Trim();
                if (!string.Equals(entity.ScreenId, sid, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(entity.ScreenCode, sid, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("记录不属于该大屏");
            }
            if (!string.IsNullOrWhiteSpace(widgetId)
                && !string.Equals(entity.WidgetId, widgetId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("记录不属于该控件");

            var wasClosed = string.Equals(entity.Status, "closed", StringComparison.OrdinalIgnoreCase)
                            || entity.EndAt != null;
            var station = (entity.StationCode ?? "").Trim();
            var qty = entity.Qty;
            var okQty = entity.OkQty;
            var cycleSec = entity.CycleSec;
            var productType = entity.ProductType;
            var kind = string.IsNullOrWhiteSpace(metricKind) ? "output" : metricKind.Trim().ToLowerInvariant();
            var statDate = (entity.EndAt ?? entity.StartAt).ToLocalTime().Date;

            _db.BigScreenProductionCycles.Remove(entity);
            await _db.SaveChangesAsync(ct);

            // 已关窗并写入过日汇总的记录：回滚对应产量，避免删行后汇总虚高
            if (wasClosed && !string.IsNullOrWhiteSpace(station) && qty != 0)
            {
                try
                {
                    await _stats.IncrementAsync(new IncrementProductionStatRequest
                    {
                        StationCode = station,
                        MetricKind = kind,
                        ProductType = productType,
                        StatDate = statDate,
                        QtyDelta = -qty,
                        OkQtyDelta = okQty.HasValue ? -okQty.Value : null,
                        CycleSec = cycleSec
                    }, ct);
                }
                catch
                {
                    // 明细已删；汇总回滚失败不阻断删除
                }
            }
        }

        private static DateTime RangeStart(string period, DateTime today) =>
            (period ?? "day").ToLowerInvariant() switch
            {
                "week" => today.AddDays(-90),
                "month" => today.AddDays(-365),
                "year" => today.AddDays(-365 * 3),
                "today" => today,
                _ => today.AddDays(-14)
            };

        private static string PeriodLabel(DateTime d, string period) =>
            (period ?? "day").ToLowerInvariant() switch
            {
                "week" => $"{ISOWeekYear(d)}-W{ISOWeek(d):00}",
                "month" => d.ToString("yyyy-MM"),
                "year" => d.ToString("yyyy"),
                _ => d.ToString("yyyy-MM-dd")
            };

        private static int ISOWeek(DateTime d) =>
            CultureInfo.InvariantCulture.Calendar.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);

        private static int ISOWeekYear(DateTime d) => d.Year;
    }
}
