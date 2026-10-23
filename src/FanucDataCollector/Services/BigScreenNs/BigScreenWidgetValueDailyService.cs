using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    public interface IBigScreenWidgetValueDailyService
    {
        Task EnsureTableAsync(CancellationToken ct = default);
        Task<BigScreenWidgetValueDaily> UpsertAsync(ReportWidgetValueDailyRequest req, CancellationToken ct = default);
        Task<List<BigScreenWidgetValueDaily>> ListAsync(
            string screenId,
            string widgetId,
            DateTime? from,
            DateTime? to,
            CancellationToken ct = default);
    }

    public class ReportWidgetValueDailyRequest
    {
        public string ScreenId { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string? Title { get; set; }
        public string? Unit { get; set; }
        public double NumericValue { get; set; }
        public string? TextValue { get; set; }
        /// <summary>本地日 YYYY-MM-DD；空则用服务器本地日</summary>
        public string? StatDate { get; set; }
    }

    public class BigScreenWidgetValueDailyService : IBigScreenWidgetValueDailyService
    {
        private readonly DeviceCollectionDbContext _db;
        private static int _ensured;

        public BigScreenWidgetValueDailyService(DeviceCollectionDbContext db) => _db = db;

        public async Task EnsureTableAsync(CancellationToken ct = default)
        {
            if (Interlocked.CompareExchange(ref _ensured, 1, 0) != 0) return;
            try
            {
                await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `big_screen_widget_value_daily` (
  `id` bigint NOT NULL AUTO_INCREMENT,
  `screen_id` varchar(64) NOT NULL,
  `widget_id` varchar(128) NOT NULL,
  `title` varchar(200) NULL,
  `unit` varchar(64) NULL,
  `stat_date` date NOT NULL,
  `numeric_value` double NULL,
  `text_value` varchar(256) NULL,
  `captured_at` datetime(6) NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `ix_bs_wvd_screen_widget_date` (`screen_id`,`widget_id`,`stat_date`),
  KEY `ix_bs_wvd_screen_widget` (`screen_id`,`widget_id`,`stat_date`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;", ct);
            }
            catch
            {
                Interlocked.Exchange(ref _ensured, 0);
                throw;
            }
        }

        public async Task<BigScreenWidgetValueDaily> UpsertAsync(
            ReportWidgetValueDailyRequest req,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.ScreenId))
                throw new ArgumentException("screenId 不能为空");
            if (string.IsNullOrWhiteSpace(req.WidgetId))
                throw new ArgumentException("widgetId 不能为空");

            await EnsureTableAsync(ct);

            var day = ParseStatDate(req.StatDate);
            var entity = await _db.BigScreenWidgetValueDailies
                .FirstOrDefaultAsync(
                    x => x.ScreenId == req.ScreenId && x.WidgetId == req.WidgetId && x.StatDate == day,
                    ct);

            if (entity == null)
            {
                entity = new BigScreenWidgetValueDaily
                {
                    ScreenId = req.ScreenId.Trim(),
                    WidgetId = req.WidgetId.Trim(),
                    StatDate = day
                };
                _db.BigScreenWidgetValueDailies.Add(entity);
            }

            entity.Title = Trunc(req.Title, 200);
            entity.Unit = Trunc(req.Unit, 64);
            entity.NumericValue = req.NumericValue;
            entity.TextValue = Trunc(req.TextValue, 256);
            entity.CapturedAt = DateTime.Now;

            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<List<BigScreenWidgetValueDaily>> ListAsync(
            string screenId,
            string widgetId,
            DateTime? from,
            DateTime? to,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(screenId) || string.IsNullOrWhiteSpace(widgetId))
                return new List<BigScreenWidgetValueDaily>();

            await EnsureTableAsync(ct);

            var q = _db.BigScreenWidgetValueDailies.AsNoTracking()
                .Where(x => x.ScreenId == screenId && x.WidgetId == widgetId);
            if (from.HasValue)
            {
                var f = from.Value.Date;
                q = q.Where(x => x.StatDate >= f);
            }
            if (to.HasValue)
            {
                var t = to.Value.Date;
                q = q.Where(x => x.StatDate <= t);
            }
            return await q.OrderBy(x => x.StatDate).ToListAsync(ct);
        }

        private static DateTime ParseStatDate(string? raw)
        {
            if (!string.IsNullOrWhiteSpace(raw) &&
                DateTime.TryParse(raw, out var d))
                return d.Date;
            return DateTime.Today;
        }

        private static string? Trunc(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length <= max ? s : s[..max];
        }
    }
}
