using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FanucDataCollector.Services.SubFrontendNs
{
    public interface ISubFrontendService
    {
        Task<List<SubFrontend>> ListAsync(bool? enable, CancellationToken ct = default);
        Task<SubFrontend?> GetAsync(long id, CancellationToken ct = default);
        Task<SubFrontend?> GetByCodeAsync(string code, bool requireEnable = false, CancellationToken ct = default);
        Task<SubFrontend> CreateAsync(UpsertSubFrontendRequest req, CancellationToken ct = default);
        Task<SubFrontend> UpdateAsync(long id, UpsertSubFrontendRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);
    }

    public class UpsertSubFrontendRequest
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public string NavMode { get; set; } = "sidebar";
        public string? Description { get; set; }
        public string LayoutJson { get; set; } = "{\"pages\":[]}";
        public object? Layout { get; set; }
    }

    public class SubFrontendService : ISubFrontendService
    {
        private static readonly Regex CodePattern = new("^[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}$", RegexOptions.Compiled);
        private readonly DeviceCollectionDbContext _db;

        public SubFrontendService(DeviceCollectionDbContext db)
        {
            _db = db;
        }

        public Task<List<SubFrontend>> ListAsync(bool? enable, CancellationToken ct = default)
        {
            var q = _db.SubFrontends.AsNoTracking().AsQueryable();
            if (enable.HasValue) q = q.Where(x => x.Enable == enable.Value);
            return q.OrderByDescending(x => x.Id).ToListAsync(ct);
        }

        public Task<SubFrontend?> GetAsync(long id, CancellationToken ct = default)
            => _db.SubFrontends.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

        public Task<SubFrontend?> GetByCodeAsync(string code, bool requireEnable = false, CancellationToken ct = default)
        {
            var c = (code ?? "").Trim();
            var q = _db.SubFrontends.AsNoTracking().Where(x => x.Code == c);
            if (requireEnable) q = q.Where(x => x.Enable);
            return q.FirstOrDefaultAsync(ct);
        }

        public async Task<SubFrontend> CreateAsync(UpsertSubFrontendRequest req, CancellationToken ct = default)
        {
            var entity = new SubFrontend();
            Apply(entity, req);
            await EnsureUniqueCodeAsync(entity.Code, null, ct);
            _db.SubFrontends.Add(entity);
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<SubFrontend> UpdateAsync(long id, UpsertSubFrontendRequest req, CancellationToken ct = default)
        {
            var entity = await _db.SubFrontends.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("子前端不存在");
            Apply(entity, req);
            await EnsureUniqueCodeAsync(entity.Code, id, ct);
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.SubFrontends.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("子前端不存在");
            _db.SubFrontends.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        private async Task EnsureUniqueCodeAsync(string code, long? excludeId, CancellationToken ct)
        {
            var exists = await _db.SubFrontends.AnyAsync(
                x => x.Code == code && (!excludeId.HasValue || x.Id != excludeId.Value), ct);
            if (exists) throw new ArgumentException($"编码已存在：{code}");
        }

        private static void Apply(SubFrontend entity, UpsertSubFrontendRequest req)
        {
            var code = (req.Code ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("code 必填");
            if (!CodePattern.IsMatch(code))
                throw new ArgumentException("code 仅允许字母数字开头，后跟字母数字_-，最长 63");
            if (string.IsNullOrWhiteSpace(req.Name)) throw new ArgumentException("name 必填");

            var nav = string.IsNullOrWhiteSpace(req.NavMode) ? "sidebar" : req.NavMode.Trim().ToLowerInvariant();
            if (nav is not ("sidebar" or "bottom" or "both"))
                throw new ArgumentException("navMode 仅支持 sidebar / bottom / both");

            var json = ResolveLayoutJson(req);
            ValidateLayoutJson(json);

            entity.Code = code;
            entity.Name = req.Name.Trim();
            entity.Enable = req.Enable;
            entity.NavMode = nav;
            entity.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
            entity.LayoutJson = json;
        }

        private static string ResolveLayoutJson(UpsertSubFrontendRequest req)
        {
            if (req.Layout != null)
                return JsonSerializer.Serialize(req.Layout);
            if (!string.IsNullOrWhiteSpace(req.LayoutJson))
                return req.LayoutJson.Trim();
            return "{\"pages\":[]}";
        }

        private static void ValidateLayoutJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("layoutJson 必须是对象");
                if (!doc.RootElement.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
                    throw new ArgumentException("layoutJson.pages 必须是数组");
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"layoutJson 不是合法 JSON：{ex.Message}");
            }
        }
    }
}
