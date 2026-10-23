using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace FanucDataCollector.Services.BigScreenNs
{
    public interface IProductionStatService
    {
        Task<List<ProductionStatRowDto>> QueryAsync(ProductionStatQuery q, CancellationToken ct = default);
        Task<ProductionStatDaily> UpsertAsync(UpsertProductionStatRequest req, CancellationToken ct = default);
        Task<ProductionStatDaily> IncrementAsync(IncrementProductionStatRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);
        Task<int> RebuildFromWorkReportsAsync(DateTime from, DateTime to, CancellationToken ct = default);
    }

    public class ProductionStatQuery
    {
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public string? StationCode { get; set; }
        public string? MetricKind { get; set; }
        /// <summary>day | week | month | year</summary>
        public string Period { get; set; } = "day";
        public string? ProductType { get; set; }
        public bool GroupByProduct { get; set; }
    }

    public class UpsertProductionStatRequest
    {
        public string StationCode { get; set; } = string.Empty;
        public string MetricKind { get; set; } = "output";
        public string? ProductType { get; set; }
        public DateTime StatDate { get; set; }
        public decimal Qty { get; set; }
        public decimal? OkQty { get; set; }
        public decimal? CycleSec { get; set; }
        public decimal? WeldLenM { get; set; }
        public string? ExtraJson { get; set; }
    }

    public class IncrementProductionStatRequest
    {
        public string StationCode { get; set; } = string.Empty;
        public string MetricKind { get; set; } = "output";
        public string? ProductType { get; set; }
        public DateTime? StatDate { get; set; }
        public decimal QtyDelta { get; set; } = 1;
        public decimal? OkQtyDelta { get; set; }
        public decimal? CycleSec { get; set; }
        public decimal? WeldLenMDelta { get; set; }
    }

    public class ProductionStatRowDto
    {
        public string PeriodLabel { get; set; } = string.Empty;
        public string StationCode { get; set; } = string.Empty;
        public string MetricKind { get; set; } = "output";
        public string ProductType { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal? OkQty { get; set; }
        public string OkRate { get; set; } = "—";
        public decimal? CycleSec { get; set; }
        public decimal? WeldLenM { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
    }

    public class ProductionStatService : IProductionStatService
    {
        private readonly DeviceCollectionDbContext _db;

        public ProductionStatService(DeviceCollectionDbContext db) => _db = db;

        public async Task<List<ProductionStatRowDto>> QueryAsync(ProductionStatQuery q, CancellationToken ct = default)
        {
            var to = (q.To ?? DateTime.Today).Date;
            var from = (q.From ?? to.AddDays(-30)).Date;
            if (from > to) (from, to) = (to, from);

            var metric = string.IsNullOrWhiteSpace(q.MetricKind) ? null : q.MetricKind.Trim().ToLowerInvariant();
            var station = string.IsNullOrWhiteSpace(q.StationCode) ? null : q.StationCode.Trim();
            var ptype = q.ProductType == null ? null : q.ProductType.Trim();

            var raw = await _db.ProductionStatDailies.AsNoTracking()
                .Where(x => x.StatDate >= from && x.StatDate <= to)
                .Where(x => station == null || x.StationCode == station)
                .Where(x => metric == null || x.MetricKind == metric)
                .Where(x => ptype == null || x.ProductType == ptype)
                .OrderBy(x => x.StatDate)
                .ToListAsync(ct);

            var period = (q.Period ?? "day").Trim().ToLowerInvariant();
            var byProduct = q.GroupByProduct;
            return period switch
            {
                "week" => Aggregate(raw, d => ISOWeekKey(d), d => ISOWeekKey(d), byProduct),
                "month" => Aggregate(raw, d => d.ToString("yyyy-MM"), d => d.ToString("yyyy-MM"), byProduct),
                "year" => Aggregate(raw, d => d.ToString("yyyy"), d => d.ToString("yyyy"), byProduct),
                _ => raw.Select(x => ToDto(x, x.StatDate.ToString("yyyy-MM-dd"), x.StatDate, x.StatDate)).ToList()
            };
        }

        public async Task<ProductionStatDaily> UpsertAsync(UpsertProductionStatRequest req, CancellationToken ct = default)
        {
            var station = (req.StationCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(station)) throw new ArgumentException("stationCode 必填");
            var kind = string.IsNullOrWhiteSpace(req.MetricKind) ? "output" : req.MetricKind.Trim().ToLowerInvariant();
            if (kind is not ("output" or "weld" or "cycle" or "custom"))
                throw new ArgumentException("metricKind 仅支持 output|weld|cycle|custom");
            var date = req.StatDate.Date;
            var ptype = (req.ProductType ?? "").Trim();

            var entity = await _db.ProductionStatDailies
                .FirstOrDefaultAsync(x => x.StationCode == station && x.MetricKind == kind && x.StatDate == date && x.ProductType == ptype, ct);
            if (entity == null)
            {
                entity = new ProductionStatDaily
                {
                    StationCode = station,
                    MetricKind = kind,
                    ProductType = ptype,
                    StatDate = date
                };
                _db.ProductionStatDailies.Add(entity);
            }

            entity.Qty = req.Qty;
            entity.OkQty = req.OkQty;
            entity.CycleSec = req.CycleSec;
            entity.WeldLenM = req.WeldLenM;
            entity.ExtraJson = req.ExtraJson;
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<ProductionStatDaily> IncrementAsync(IncrementProductionStatRequest req, CancellationToken ct = default)
        {
            var station = (req.StationCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(station)) throw new ArgumentException("stationCode 必填");
            var kind = string.IsNullOrWhiteSpace(req.MetricKind) ? "output" : req.MetricKind.Trim().ToLowerInvariant();
            if (kind is not ("output" or "weld" or "cycle" or "custom"))
                throw new ArgumentException("metricKind 仅支持 output|weld|cycle|custom");
            var date = (req.StatDate ?? DateTime.Today).Date;
            var ptype = (req.ProductType ?? "").Trim();
            var qtyDelta = req.QtyDelta;
            var okDelta = req.OkQtyDelta;

            for (var attempt = 0; attempt < 4; attempt++)
            {
                var entity = await _db.ProductionStatDailies
                    .FirstOrDefaultAsync(x => x.StationCode == station && x.MetricKind == kind && x.StatDate == date && x.ProductType == ptype, ct);
                if (entity == null)
                {
                    entity = new ProductionStatDaily
                    {
                        StationCode = station,
                        MetricKind = kind,
                        ProductType = ptype,
                        StatDate = date,
                        Qty = qtyDelta,
                        OkQty = okDelta,
                        CycleSec = req.CycleSec,
                        WeldLenM = req.WeldLenMDelta,
                        UpdatedAt = DateTime.UtcNow
                    };
                    _db.ProductionStatDailies.Add(entity);
                    try
                    {
                        await _db.SaveChangesAsync(ct);
                        return entity;
                    }
                    catch (DbUpdateException)
                    {
                        _db.Entry(entity).State = EntityState.Detached;
                        continue;
                    }
                }

                if (req.CycleSec.HasValue && qtyDelta != 0)
                {
                    var oldQty = entity.Qty;
                    if (oldQty > 0 && entity.CycleSec.HasValue)
                        entity.CycleSec = (entity.CycleSec.Value * oldQty + req.CycleSec.Value * qtyDelta) / (oldQty + qtyDelta);
                    else
                        entity.CycleSec = req.CycleSec;
                }
                entity.Qty += qtyDelta;
                if (okDelta.HasValue)
                    entity.OkQty = (entity.OkQty ?? 0) + okDelta.Value;
                if (req.CycleSec.HasValue)
                    entity.CycleSec = req.CycleSec;
                if (req.WeldLenMDelta.HasValue)
                    entity.WeldLenM = (entity.WeldLenM ?? 0) + req.WeldLenMDelta.Value;
                entity.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
                return entity;
            }

            throw new InvalidOperationException("产量累加冲突，请重试");
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.ProductionStatDailies.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("统计行不存在");
            _db.ProductionStatDailies.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>从工单报工按日汇总写入 output 产量（按工位 Code）</summary>
        public async Task<int> RebuildFromWorkReportsAsync(DateTime fromDate, DateTime toDate, CancellationToken ct = default)
        {
            fromDate = fromDate.Date;
            toDate = toDate.Date;
            var reports = await (
                from r in _db.WorkOrderReports.AsNoTracking()
                join wo in _db.WorkOrders.AsNoTracking() on r.WorkOrderId equals wo.Id
                join st in _db.Stations.AsNoTracking() on wo.StationId equals st.Id into stj
                from st in stj.DefaultIfEmpty()
                where r.CreatedAt >= fromDate && r.CreatedAt < toDate.AddDays(1)
                select new
                {
                    Day = r.CreatedAt.Date,
                    StationCode = st != null ? st.Code : "UNKNOWN",
                    r.ReportQty
                }
            ).ToListAsync(ct);

            var groups = reports
                .GroupBy(x => new { x.StationCode, x.Day })
                .Select(g => new { g.Key.StationCode, g.Key.Day, Qty = g.Sum(x => x.ReportQty) })
                .ToList();

            var n = 0;
            foreach (var g in groups)
            {
                await UpsertAsync(new UpsertProductionStatRequest
                {
                    StationCode = g.StationCode,
                    MetricKind = "output",
                    StatDate = g.Day,
                    Qty = g.Qty,
                    OkQty = g.Qty
                }, ct);
                n++;
            }
            return n;
        }

        private static List<ProductionStatRowDto> Aggregate(
            List<ProductionStatDaily> raw,
            Func<DateTime, string> keyFn,
            Func<DateTime, string> labelFn,
            bool byProduct)
        {
            return raw
                .GroupBy(x => new { Key = keyFn(x.StatDate), x.StationCode, x.MetricKind, ProductType = byProduct ? x.ProductType : "" })
                .Select(g =>
                {
                    var first = g.OrderBy(x => x.StatDate).First();
                    var qty = g.Sum(x => x.Qty);
                    var ok = g.Where(x => x.OkQty != null).Sum(x => x.OkQty!.Value);
                    var hasOk = g.Any(x => x.OkQty != null);
                    var cycleAvg = g.Where(x => x.CycleSec != null).Select(x => x.CycleSec!.Value).DefaultIfEmpty().Average();
                    var hasCycle = g.Any(x => x.CycleSec != null);
                    var weld = g.Where(x => x.WeldLenM != null).Sum(x => x.WeldLenM!.Value);
                    var hasWeld = g.Any(x => x.WeldLenM != null);
                    return new ProductionStatRowDto
                    {
                        PeriodLabel = labelFn(first.StatDate),
                        StationCode = g.Key.StationCode,
                        MetricKind = g.Key.MetricKind,
                        ProductType = g.Key.ProductType,
                        Qty = qty,
                        OkQty = hasOk ? ok : null,
                        OkRate = hasOk && qty > 0 ? $"{(ok / qty * 100m):0.0}%" : "—",
                        CycleSec = hasCycle ? Math.Round(cycleAvg, 2) : null,
                        WeldLenM = hasWeld ? weld : null,
                        FromDate = g.Min(x => x.StatDate),
                        ToDate = g.Max(x => x.StatDate)
                    };
                })
                .OrderBy(x => x.FromDate)
                .ThenBy(x => x.StationCode)
                .ThenBy(x => x.ProductType)
                .ToList();
        }

        private static ProductionStatRowDto ToDto(ProductionStatDaily x, string label, DateTime from, DateTime to)
        {
            var okRate = x.OkQty != null && x.Qty > 0
                ? $"{(x.OkQty.Value / x.Qty * 100m):0.0}%"
                : "—";
            return new ProductionStatRowDto
            {
                PeriodLabel = label,
                StationCode = x.StationCode,
                MetricKind = x.MetricKind,
                ProductType = x.ProductType,
                Qty = x.Qty,
                OkQty = x.OkQty,
                OkRate = okRate,
                CycleSec = x.CycleSec,
                WeldLenM = x.WeldLenM,
                FromDate = from,
                ToDate = to
            };
        }

        private static string ISOWeekKey(DateTime d)
        {
            var cal = CultureInfo.InvariantCulture.Calendar;
            var week = cal.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
            return $"{d:yyyy}-W{week:00}";
        }
    }
}
