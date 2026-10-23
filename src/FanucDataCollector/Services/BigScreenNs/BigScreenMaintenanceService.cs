using System.Text.Json;
using System.Text.RegularExpressions;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    public interface IBigScreenWidgetStateService
    {
        Task<List<BigScreenWidgetState>> ListByScreenAsync(string screenId, CancellationToken ct = default);
        Task<BigScreenWidgetState?> GetAsync(string screenId, string widgetId, CancellationToken ct = default);
        Task<BigScreenWidgetState> UpsertAsync(string screenId, string widgetId, string stateJson, CancellationToken ct = default);
        Task DeleteAsync(string screenId, string widgetId, CancellationToken ct = default);
    }

    public class UpsertBigScreenWidgetStateRequest
    {
        public object? State { get; set; }
        public string? StateJson { get; set; }
    }

    public class BigScreenWidgetStateService : IBigScreenWidgetStateService
    {
        private static readonly Regex ScreenIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,62}$", RegexOptions.Compiled);
        private static readonly Regex WidgetIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,127}$", RegexOptions.Compiled);

        private readonly DeviceCollectionDbContext _db;

        public BigScreenWidgetStateService(DeviceCollectionDbContext db) => _db = db;

        public Task<List<BigScreenWidgetState>> ListByScreenAsync(string screenId, CancellationToken ct = default)
        {
            var sid = NormalizeScreenId(screenId);
            return _db.BigScreenWidgetStates.AsNoTracking()
                .Where(x => x.ScreenId == sid)
                .OrderBy(x => x.WidgetId)
                .ToListAsync(ct);
        }

        public Task<BigScreenWidgetState?> GetAsync(string screenId, string widgetId, CancellationToken ct = default)
        {
            var sid = NormalizeScreenId(screenId);
            var wid = NormalizeWidgetId(widgetId);
            return _db.BigScreenWidgetStates.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ScreenId == sid && x.WidgetId == wid, ct);
        }

        public async Task<BigScreenWidgetState> UpsertAsync(
            string screenId, string widgetId, string stateJson, CancellationToken ct = default)
        {
            var sid = NormalizeScreenId(screenId);
            var wid = NormalizeWidgetId(widgetId);
            var json = ValidateStateJson(stateJson);

            var entity = await _db.BigScreenWidgetStates
                .FirstOrDefaultAsync(x => x.ScreenId == sid && x.WidgetId == wid, ct);
            if (entity == null)
            {
                entity = new BigScreenWidgetState
                {
                    ScreenId = sid,
                    WidgetId = wid,
                    StateJson = json,
                    UpdatedAt = DateTime.UtcNow
                };
                _db.BigScreenWidgetStates.Add(entity);
            }
            else
            {
                entity.StateJson = json;
                entity.UpdatedAt = DateTime.UtcNow;
            }

            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteAsync(string screenId, string widgetId, CancellationToken ct = default)
        {
            var sid = NormalizeScreenId(screenId);
            var wid = NormalizeWidgetId(widgetId);
            var entity = await _db.BigScreenWidgetStates
                .FirstOrDefaultAsync(x => x.ScreenId == sid && x.WidgetId == wid, ct);
            if (entity == null) return;
            _db.BigScreenWidgetStates.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        public static string ResolveStateJson(UpsertBigScreenWidgetStateRequest req)
        {
            if (req.State != null)
            {
                if (req.State is JsonElement el)
                    return el.GetRawText();
                return JsonSerializer.Serialize(req.State);
            }
            if (!string.IsNullOrWhiteSpace(req.StateJson))
                return req.StateJson.Trim();
            return "{}";
        }

        private static string NormalizeScreenId(string screenId)
        {
            var c = (screenId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(c) || !ScreenIdPattern.IsMatch(c))
                throw new ArgumentException("screenId 非法");
            return c;
        }

        private static string NormalizeWidgetId(string widgetId)
        {
            var id = (widgetId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(id) || !WidgetIdPattern.IsMatch(id))
                throw new ArgumentException("widgetId 非法");
            return id;
        }

        private static string ValidateStateJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("stateJson 必须是对象");
                return doc.RootElement.GetRawText();
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"stateJson 不是合法 JSON：{ex.Message}");
            }
        }
    }

    public interface IBigScreenMaintenanceService
    {
        Task<List<BigScreenMaintenanceRecord>> ListAsync(
            string screenId, string? widgetId, string? equipmentKey,
            DateTime? from, DateTime? to, CancellationToken ct = default);
        Task<BigScreenMaintenanceRecord> AddAsync(AddMaintenanceRecordRequest req, CancellationToken ct = default);
    }

    public class AddMaintenanceRecordRequest
    {
        public string ScreenId { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string EquipmentKey { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        /// <summary>done / reset / snooze</summary>
        public string ActionName { get; set; } = "done";
        public double? ValueAtAction { get; set; }
        public string? Mode { get; set; }
        public string? OperatorName { get; set; }
        public string? Remark { get; set; }
        public string? ImageUrl { get; set; }
    }

    public class BigScreenMaintenanceService : IBigScreenMaintenanceService
    {
        private readonly DeviceCollectionDbContext _db;

        public BigScreenMaintenanceService(DeviceCollectionDbContext db) => _db = db;

        public Task<List<BigScreenMaintenanceRecord>> ListAsync(
            string screenId, string? widgetId, string? equipmentKey,
            DateTime? from, DateTime? to, CancellationToken ct = default)
        {
            var sid = (screenId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sid)) throw new ArgumentException("screenId 必填");

            var q = _db.BigScreenMaintenanceRecords.AsNoTracking().Where(x => x.ScreenId == sid);
            if (!string.IsNullOrWhiteSpace(widgetId))
            {
                var wid = widgetId.Trim();
                q = q.Where(x => x.WidgetId == wid);
            }
            if (!string.IsNullOrWhiteSpace(equipmentKey))
            {
                var ek = equipmentKey.Trim();
                q = q.Where(x => x.EquipmentKey == ek);
            }
            if (from.HasValue) q = q.Where(x => x.CreatedAt >= from.Value);
            if (to.HasValue) q = q.Where(x => x.CreatedAt <= to.Value);
            return q.OrderByDescending(x => x.CreatedAt).Take(2000).ToListAsync(ct);
        }

        public async Task<BigScreenMaintenanceRecord> AddAsync(AddMaintenanceRecordRequest req, CancellationToken ct = default)
        {
            var sid = (req.ScreenId ?? "").Trim();
            var wid = (req.WidgetId ?? "").Trim();
            var ek = (req.EquipmentKey ?? "").Trim();
            var title = (req.Title ?? "").Trim();
            var action = (req.ActionName ?? "done").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(sid)) throw new ArgumentException("screenId 必填");
            if (string.IsNullOrWhiteSpace(wid)) throw new ArgumentException("widgetId 必填");
            if (string.IsNullOrWhiteSpace(ek)) ek = wid;
            if (string.IsNullOrWhiteSpace(title)) title = "保养";
            if (action is not ("done" or "reset" or "snooze")) action = "done";

            var entity = new BigScreenMaintenanceRecord
            {
                ScreenId = sid,
                WidgetId = wid,
                EquipmentKey = ek,
                Title = title,
                ActionName = action,
                ValueAtAction = req.ValueAtAction,
                Mode = string.IsNullOrWhiteSpace(req.Mode) ? null : req.Mode.Trim(),
                OperatorName = string.IsNullOrWhiteSpace(req.OperatorName) ? null : req.OperatorName.Trim(),
                Remark = string.IsNullOrWhiteSpace(req.Remark) ? null : req.Remark.Trim(),
                ImageUrl = string.IsNullOrWhiteSpace(req.ImageUrl) ? null : req.ImageUrl.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _db.BigScreenMaintenanceRecords.Add(entity);
            await _db.SaveChangesAsync(ct);
            return entity;
        }
    }
}
