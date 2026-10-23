using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    public interface IBigScreenInspectionService
    {
        Task<List<BigScreenInspectionRecord>> ListAsync(string checklistId, DateTime? from, DateTime? to, CancellationToken ct = default);
        Task<Dictionary<string, bool>> LatestStatusAsync(string checklistId, CancellationToken ct = default);
        Task<BigScreenInspectionRecord> ConfirmAsync(ConfirmInspectionRequest req, CancellationToken ct = default);
        Task ConfirmBatchAsync(string checklistId, IEnumerable<string> itemIds, string? operatorName, CancellationToken ct = default);
    }

    public class ConfirmInspectionRequest
    {
        public string ChecklistId { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        public string? ItemTitle { get; set; }
        public bool Confirmed { get; set; } = true;
        public string? OperatorName { get; set; }
        public string? Remark { get; set; }
        public string? ImageUrl { get; set; }
    }

    public class BigScreenInspectionService : IBigScreenInspectionService
    {
        private readonly DeviceCollectionDbContext _db;

        public BigScreenInspectionService(DeviceCollectionDbContext db) => _db = db;

        /// <summary>按服务器本地日历日，得到当天 UTC 起止（含起不含止）。</summary>
        private static (DateTime fromUtc, DateTime toUtcExclusive) GetLocalDayUtcRange(DateTime? utcNow = null)
        {
            var nowUtc = utcNow ?? DateTime.UtcNow;
            var local = nowUtc.Kind == DateTimeKind.Utc ? nowUtc.ToLocalTime() : DateTime.Now;
            var startLocal = DateTime.SpecifyKind(local.Date, DateTimeKind.Local);
            return (startLocal.ToUniversalTime(), startLocal.AddDays(1).ToUniversalTime());
        }

        public Task<List<BigScreenInspectionRecord>> ListAsync(
            string checklistId, DateTime? from, DateTime? to, CancellationToken ct = default)
        {
            var id = (checklistId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("checklistId 必填");
            var q = _db.BigScreenInspectionRecords.AsNoTracking().Where(x => x.ChecklistId == id);
            if (from.HasValue) q = q.Where(x => x.ConfirmedAt >= from.Value);
            if (to.HasValue) q = q.Where(x => x.ConfirmedAt <= to.Value);
            return q.OrderByDescending(x => x.ConfirmedAt).Take(2000).ToListAsync(ct);
        }

        /// <summary>仅返回「服务器本地日」各点检项最新状态；跨日自动视为未点检（每日重置）。</summary>
        public async Task<Dictionary<string, bool>> LatestStatusAsync(string checklistId, CancellationToken ct = default)
        {
            var id = (checklistId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("checklistId 必填");
            var (dayFrom, dayTo) = GetLocalDayUtcRange();
            var rows = await _db.BigScreenInspectionRecords.AsNoTracking()
                .Where(x => x.ChecklistId == id
                            && x.ConfirmedAt >= dayFrom && x.ConfirmedAt < dayTo)
                .OrderByDescending(x => x.ConfirmedAt)
                .Take(2000)
                .ToListAsync(ct);
            var map = new Dictionary<string, bool>();
            foreach (var r in rows)
            {
                if (!map.ContainsKey(r.ItemId)) map[r.ItemId] = r.Confirmed;
            }
            return map;
        }

        public async Task<BigScreenInspectionRecord> ConfirmAsync(ConfirmInspectionRequest req, CancellationToken ct = default)
        {
            var checklistId = (req.ChecklistId ?? "").Trim();
            var itemId = (req.ItemId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(checklistId)) throw new ArgumentException("checklistId 必填");
            if (string.IsNullOrWhiteSpace(itemId)) throw new ArgumentException("itemId 必填");

            var now = DateTime.UtcNow;
            var (dayFrom, dayTo) = GetLocalDayUtcRange(now);
            var title = string.IsNullOrWhiteSpace(req.ItemTitle) ? null : req.ItemTitle.Trim();
            var op = string.IsNullOrWhiteSpace(req.OperatorName) ? null : req.OperatorName.Trim();
            var remark = string.IsNullOrWhiteSpace(req.Remark) ? null : req.Remark.Trim();
            var imageUrl = string.IsNullOrWhiteSpace(req.ImageUrl) ? null : req.ImageUrl.Trim();
            var action = req.Confirmed ? "confirm" : "cancel";

            // 同一清单、同一点检项：每天只保留最后一次（覆盖更新）
            var existing = await _db.BigScreenInspectionRecords
                .Where(x => x.ChecklistId == checklistId && x.ItemId == itemId
                            && x.ConfirmedAt >= dayFrom && x.ConfirmedAt < dayTo)
                .OrderByDescending(x => x.ConfirmedAt)
                .FirstOrDefaultAsync(ct);

            if (existing != null)
            {
                // 同日若有多条历史脏数据，删掉除本条外的其余
                var dupes = await _db.BigScreenInspectionRecords
                    .Where(x => x.ChecklistId == checklistId && x.ItemId == itemId
                                && x.ConfirmedAt >= dayFrom && x.ConfirmedAt < dayTo
                                && x.Id != existing.Id)
                    .ToListAsync(ct);
                if (dupes.Count > 0) _db.BigScreenInspectionRecords.RemoveRange(dupes);

                existing.ItemTitle = title ?? existing.ItemTitle;
                existing.Confirmed = req.Confirmed;
                existing.ActionName = action;
                existing.OperatorName = op ?? existing.OperatorName;
                existing.Remark = remark ?? existing.Remark;
                existing.ImageUrl = imageUrl ?? existing.ImageUrl;
                existing.ConfirmedAt = now;
                await _db.SaveChangesAsync(ct);
                return existing;
            }

            var entity = new BigScreenInspectionRecord
            {
                ChecklistId = checklistId,
                ItemId = itemId,
                ItemTitle = title,
                Confirmed = req.Confirmed,
                ActionName = action,
                OperatorName = op,
                Remark = remark,
                ImageUrl = imageUrl,
                ConfirmedAt = now
            };
            _db.BigScreenInspectionRecords.Add(entity);
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task ConfirmBatchAsync(
            string checklistId, IEnumerable<string> itemIds, string? operatorName, CancellationToken ct = default)
        {
            var id = (checklistId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("checklistId 必填");
            var now = DateTime.UtcNow;
            var (dayFrom, dayTo) = GetLocalDayUtcRange(now);
            var op = string.IsNullOrWhiteSpace(operatorName) ? null : operatorName.Trim();
            var ids = itemIds.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            if (ids.Count == 0) return;

            var todays = await _db.BigScreenInspectionRecords
                .Where(x => x.ChecklistId == id && ids.Contains(x.ItemId)
                            && x.ConfirmedAt >= dayFrom && x.ConfirmedAt < dayTo)
                .ToListAsync(ct);

            foreach (var item in ids)
            {
                var group = todays.Where(x => x.ItemId == item).OrderByDescending(x => x.ConfirmedAt).ToList();
                var keep = group.FirstOrDefault();
                if (group.Count > 1)
                    _db.BigScreenInspectionRecords.RemoveRange(group.Skip(1));

                if (keep != null)
                {
                    keep.Confirmed = true;
                    keep.ActionName = "confirm";
                    keep.OperatorName = op ?? keep.OperatorName;
                    keep.ConfirmedAt = now;
                }
                else
                {
                    _db.BigScreenInspectionRecords.Add(new BigScreenInspectionRecord
                    {
                        ChecklistId = id,
                        ItemId = item,
                        Confirmed = true,
                        ActionName = "confirm",
                        OperatorName = op,
                        ConfirmedAt = now
                    });
                }
            }
            await _db.SaveChangesAsync(ct);
        }
    }

    public interface IBigScreenActionLogService
    {
        Task<List<BigScreenActionLog>> ListAsync(string? screenId, DateTime? from, DateTime? to, int limit = 200, CancellationToken ct = default);
        Task<BigScreenActionLog> AddAsync(AddActionLogRequest req, CancellationToken ct = default);
        Task ClearAsync(string? screenId, CancellationToken ct = default);
    }

    public class AddActionLogRequest
    {
        public string? ScreenId { get; set; }
        public string? OperatorName { get; set; }
        public string ActionName { get; set; } = string.Empty;
        public string? DetailText { get; set; }
    }

    public class BigScreenActionLogService : IBigScreenActionLogService
    {
        private readonly DeviceCollectionDbContext _db;

        public BigScreenActionLogService(DeviceCollectionDbContext db) => _db = db;

        public Task<List<BigScreenActionLog>> ListAsync(
            string? screenId, DateTime? from, DateTime? to, int limit = 200, CancellationToken ct = default)
        {
            var q = _db.BigScreenActionLogs.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(screenId))
                q = q.Where(x => x.ScreenId == screenId.Trim());
            if (from.HasValue) q = q.Where(x => x.CreatedAt >= from.Value);
            if (to.HasValue) q = q.Where(x => x.CreatedAt <= to.Value);
            return q.OrderByDescending(x => x.CreatedAt).Take(Math.Clamp(limit, 1, 1000)).ToListAsync(ct);
        }

        public async Task<BigScreenActionLog> AddAsync(AddActionLogRequest req, CancellationToken ct = default)
        {
            var action = (req.ActionName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(action)) throw new ArgumentException("actionName 必填");
            var entity = new BigScreenActionLog
            {
                ScreenId = string.IsNullOrWhiteSpace(req.ScreenId) ? null : req.ScreenId.Trim(),
                OperatorName = string.IsNullOrWhiteSpace(req.OperatorName) ? "操作员" : req.OperatorName.Trim(),
                ActionName = action,
                DetailText = string.IsNullOrWhiteSpace(req.DetailText) ? null : req.DetailText.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _db.BigScreenActionLogs.Add(entity);
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task ClearAsync(string? screenId, CancellationToken ct = default)
        {
            var q = _db.BigScreenActionLogs.AsQueryable();
            if (!string.IsNullOrWhiteSpace(screenId))
                q = q.Where(x => x.ScreenId == screenId.Trim());
            _db.BigScreenActionLogs.RemoveRange(await q.ToListAsync(ct));
            await _db.SaveChangesAsync(ct);
        }
    }
}
