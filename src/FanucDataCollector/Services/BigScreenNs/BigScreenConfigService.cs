using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FanucDataCollector.Services.BigScreenNs
{
    public interface IBigScreenConfigService
    {
        Task<List<BigScreen>> ListAsync(bool? enable, CancellationToken ct = default);
        Task<BigScreen?> GetAsync(long id, CancellationToken ct = default);
        Task<BigScreen?> GetByCodeAsync(string code, bool requireEnable = false, CancellationToken ct = default);
        Task<BigScreen> CreateAsync(UpsertBigScreenRequest req, CancellationToken ct = default);
        Task<BigScreen> UpdateAsync(long id, UpsertBigScreenRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);
    }

    public class UpsertBigScreenRequest
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int DesignWidth { get; set; } = 1920;
        public int DesignHeight { get; set; } = 1080;
        public string? Background { get; set; }
        public string ScaleMode { get; set; } = "stretch";
        public string? LayoutJson { get; set; }
        public object? Layout { get; set; }
        public string? Description { get; set; }
    }

    public class BigScreenConfigService : IBigScreenConfigService
    {
        private static readonly Regex CodePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,62}$", RegexOptions.Compiled);
        private readonly DeviceCollectionDbContext _db;

        public BigScreenConfigService(DeviceCollectionDbContext db) => _db = db;

        public Task<List<BigScreen>> ListAsync(bool? enable, CancellationToken ct = default)
        {
            var q = _db.BigScreens.AsNoTracking().AsQueryable();
            if (enable.HasValue) q = q.Where(x => x.Enable == enable.Value);
            return q.OrderByDescending(x => x.UpdatedAt).ToListAsync(ct);
        }

        public Task<BigScreen?> GetAsync(long id, CancellationToken ct = default)
            => _db.BigScreens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

        public Task<BigScreen?> GetByCodeAsync(string code, bool requireEnable = false, CancellationToken ct = default)
        {
            var c = (code ?? "").Trim();
            var q = _db.BigScreens.AsNoTracking().Where(x => x.Code == c);
            if (requireEnable) q = q.Where(x => x.Enable);
            return q.FirstOrDefaultAsync(ct);
        }

        public async Task<BigScreen> CreateAsync(UpsertBigScreenRequest req, CancellationToken ct = default)
        {
            var entity = new BigScreen();
            Apply(entity, req, isCreate: true);
            await EnsureUniqueCodeAsync(entity.Code, null, ct);
            _db.BigScreens.Add(entity);
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<BigScreen> UpdateAsync(long id, UpsertBigScreenRequest req, CancellationToken ct = default)
        {
            var entity = await _db.BigScreens.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("大屏不存在");
            Apply(entity, req, isCreate: false);
            await EnsureUniqueCodeAsync(entity.Code, id, ct);
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.BigScreens.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("大屏不存在");
            _db.BigScreens.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        private async Task EnsureUniqueCodeAsync(string code, long? excludeId, CancellationToken ct)
        {
            var exists = await _db.BigScreens.AnyAsync(
                x => x.Code == code && (!excludeId.HasValue || x.Id != excludeId.Value), ct);
            if (exists) throw new ArgumentException($"编码已存在：{code}");
        }

        private static void Apply(BigScreen entity, UpsertBigScreenRequest req, bool isCreate)
        {
            var code = (req.Code ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("code 必填");
            if (!CodePattern.IsMatch(code))
                throw new ArgumentException("code 仅允许字母数字开头，后跟字母数字_-，最长 63");
            if (string.IsNullOrWhiteSpace(req.Name)) throw new ArgumentException("name 必填");

            entity.Code = code;
            entity.Name = req.Name.Trim();
            entity.Enable = req.Enable;
            entity.DesignWidth = Math.Clamp(req.DesignWidth <= 0 ? 1920 : req.DesignWidth, 800, 7680);
            entity.DesignHeight = Math.Clamp(req.DesignHeight <= 0 ? 1080 : req.DesignHeight, 600, 4320);
            entity.Background = string.IsNullOrWhiteSpace(req.Background) ? null : req.Background.Trim();
            var mode = (req.ScaleMode ?? "stretch").Trim().ToLowerInvariant();
            entity.ScaleMode = mode is "cover" or "contain" or "actual" ? mode : "stretch";
            entity.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();

            // 仅改元数据、未带 layout 时保留原布局，避免被 widgets:[] 清空
            if (TryResolveLayoutJson(req, out var json))
                entity.LayoutJson = json;
            else if (isCreate)
                entity.LayoutJson = "{\"widgets\":[]}";

            if (entity.CreatedAt == default) entity.CreatedAt = DateTime.UtcNow;
            entity.UpdatedAt = DateTime.UtcNow;
        }

        private static bool TryResolveLayoutJson(UpsertBigScreenRequest req, out string json)
        {
            if (req.Layout != null)
            {
                if (req.Layout is JsonElement el)
                {
                    json = el.GetRawText();
                    return true;
                }
                json = JsonSerializer.Serialize(req.Layout);
                return true;
            }
            if (!string.IsNullOrWhiteSpace(req.LayoutJson))
            {
                json = req.LayoutJson.Trim();
                return true;
            }
            json = string.Empty;
            return false;
        }
    }
}
