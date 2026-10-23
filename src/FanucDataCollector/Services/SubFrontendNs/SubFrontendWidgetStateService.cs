using System.Text.Json;
using System.Text.RegularExpressions;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.SubFrontendNs
{
    public interface ISubFrontendWidgetStateService
    {
        Task<List<SubFrontendWidgetState>> ListByConsoleAsync(string consoleCode, CancellationToken ct = default);
        Task<SubFrontendWidgetState?> GetAsync(string consoleCode, string widgetId, CancellationToken ct = default);
        Task<SubFrontendWidgetState> UpsertAsync(string consoleCode, string widgetId, string stateJson, CancellationToken ct = default);
        Task DeleteAsync(string consoleCode, string widgetId, CancellationToken ct = default);
    }

    public class UpsertWidgetStateRequest
    {
        /// <summary>完整状态 JSON 对象或字符串</summary>
        public object? State { get; set; }
        public string? StateJson { get; set; }
    }

    public class SubFrontendWidgetStateService : ISubFrontendWidgetStateService
    {
        private static readonly Regex CodePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,62}$", RegexOptions.Compiled);
        private static readonly Regex WidgetIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,127}$", RegexOptions.Compiled);

        private readonly DeviceCollectionDbContext _db;

        public SubFrontendWidgetStateService(DeviceCollectionDbContext db)
        {
            _db = db;
        }

        public Task<List<SubFrontendWidgetState>> ListByConsoleAsync(string consoleCode, CancellationToken ct = default)
        {
            var code = NormalizeCode(consoleCode);
            return _db.SubFrontendWidgetStates.AsNoTracking()
                .Where(x => x.ConsoleCode == code)
                .OrderBy(x => x.WidgetId)
                .ToListAsync(ct);
        }

        public Task<SubFrontendWidgetState?> GetAsync(string consoleCode, string widgetId, CancellationToken ct = default)
        {
            var code = NormalizeCode(consoleCode);
            var wid = NormalizeWidgetId(widgetId);
            return _db.SubFrontendWidgetStates.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ConsoleCode == code && x.WidgetId == wid, ct);
        }

        public async Task<SubFrontendWidgetState> UpsertAsync(
            string consoleCode, string widgetId, string stateJson, CancellationToken ct = default)
        {
            var code = NormalizeCode(consoleCode);
            var wid = NormalizeWidgetId(widgetId);
            var json = ValidateStateJson(stateJson);

            var entity = await _db.SubFrontendWidgetStates
                .FirstOrDefaultAsync(x => x.ConsoleCode == code && x.WidgetId == wid, ct);
            if (entity == null)
            {
                entity = new SubFrontendWidgetState
                {
                    ConsoleCode = code,
                    WidgetId = wid,
                    StateJson = json,
                    UpdatedAt = DateTime.UtcNow
                };
                _db.SubFrontendWidgetStates.Add(entity);
            }
            else
            {
                entity.StateJson = json;
                entity.UpdatedAt = DateTime.UtcNow;
            }

            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteAsync(string consoleCode, string widgetId, CancellationToken ct = default)
        {
            var code = NormalizeCode(consoleCode);
            var wid = NormalizeWidgetId(widgetId);
            var entity = await _db.SubFrontendWidgetStates
                .FirstOrDefaultAsync(x => x.ConsoleCode == code && x.WidgetId == wid, ct);
            if (entity == null) return;
            _db.SubFrontendWidgetStates.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        public static string ResolveStateJson(UpsertWidgetStateRequest req)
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

        private static string NormalizeCode(string code)
        {
            var c = (code ?? "").Trim();
            if (string.IsNullOrWhiteSpace(c) || !CodePattern.IsMatch(c))
                throw new ArgumentException("consoleCode 非法");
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
}
