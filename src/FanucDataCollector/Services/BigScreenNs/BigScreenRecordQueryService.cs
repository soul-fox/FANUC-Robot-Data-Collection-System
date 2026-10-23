using System.Text.Json;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.BigScreenNs
{
    public class BigScreenRecordSignalSpec
    {
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool ComputeAvg { get; set; }
    }

    public class RecordColumnWhenSpec
    {
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public string Op { get; set; } = "eq";
        public List<string> Values { get; set; } = new();
    }

    public class RecordColumnThenSpec
    {
        public string Type { get; set; } = "text";
        public string? Text { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
    }

    public class RecordColumnCaseSpec
    {
        public List<RecordColumnWhenSpec> When { get; set; } = new();
        public RecordColumnThenSpec Then { get; set; } = new();
    }

    /// <summary>布局中的列定义（含条件列）</summary>
    public class BigScreenRecordColumnSpec
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = "signal";
        public string DeviceName { get; set; } = string.Empty;
        public string SignalName { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool ComputeAvg { get; set; }
        public List<RecordColumnCaseSpec> Cases { get; set; } = new();
    }

    public class BigScreenRecordRule
    {
        public string ScreenId { get; set; } = string.Empty;
        public string ScreenCode { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string OpenDevice { get; set; } = string.Empty;
        public string OpenSignal { get; set; } = string.Empty;
        public string OpenEdge { get; set; } = "rising";
        public List<string> OpenValues { get; set; } = new();
        public string StopMode { get; set; } = "sameSignal";
        public string StopDevice { get; set; } = string.Empty;
        public string StopSignal { get; set; } = string.Empty;
        public string StopEdge { get; set; } = "falling";
        public List<string> StopValues { get; set; } = new();
        public int TimeoutSeconds { get; set; } = 300;
        public string SampleMode { get; set; } = "continuous";
        public int SampleDelayMs { get; set; }
        public int SampleIntervalMs { get; set; } = 200;
        /// <summary>单信号完成一条时的防抖（ms）</summary>
        public int DebounceMs { get; set; }
        /// <summary>实际采样的信号清单（含条件列依赖）</summary>
        public List<BigScreenRecordSignalSpec> RecordSignals { get; set; } = new();
        /// <summary>条件列定义，采样时解析写入 col:{id}</summary>
        public List<BigScreenRecordColumnSpec> ConditionalColumns { get; set; } = new();
        /// <summary>服务器当前时间列，开窗/采样时写入 col:{id}</summary>
        public List<BigScreenRecordColumnSpec> ServerDateTimeColumns { get; set; } = new();
        public string RuleKey => $"{ScreenId}:{WidgetId}";
    }

    public interface IBigScreenRecordQueryService
    {
        Task<List<BigScreenRecordSession>> ListSessionsAsync(
            string screenId, string widgetId, DateTime? from, DateTime? to, int limit, CancellationToken ct = default);
        Task<List<BigScreenRecordSample>> ListSamplesAsync(long sessionId, CancellationToken ct = default);
        Task<object> CompareAsync(
            string screenId, string widgetId,
            DateTime? from, DateTime? to, int limit, CancellationToken ct = default);
        /// <summary>按采样时刻透视为宽表行（含条件列解析）</summary>
        Task<object> ListSampleRowsAsync(
            string screenId, string widgetId, DateTime? from, DateTime? to, int limit, CancellationToken ct = default);
        /// <summary>删除开窗会话及其全部采样点</summary>
        Task DeleteSessionAsync(
            long id, string? screenId = null, string? widgetId = null, CancellationToken ct = default);
        /// <summary>删除某一采样时刻宽表行对应的全部采样点</summary>
        Task DeleteSampleMomentAsync(
            long sessionId, DateTime sampledAt, int elapsedMs,
            string? screenId = null, string? widgetId = null, CancellationToken ct = default);
    }

    public class BigScreenRecordQueryService : IBigScreenRecordQueryService
    {
        private readonly DeviceCollectionDbContext _db;

        public BigScreenRecordQueryService(DeviceCollectionDbContext db) => _db = db;

        public Task<List<BigScreenRecordSession>> ListSessionsAsync(
            string screenId, string widgetId, DateTime? from, DateTime? to, int limit, CancellationToken ct = default)
        {
            var sid = (screenId ?? "").Trim();
            var wid = (widgetId ?? "").Trim();
            if (string.IsNullOrWhiteSpace(sid)) throw new ArgumentException("screenId 必填");
            if (string.IsNullOrWhiteSpace(wid)) throw new ArgumentException("widgetId 必填");
            var take = Math.Clamp(limit <= 0 ? 200 : limit, 1, 2000);

            var q = _db.BigScreenRecordSessions.AsNoTracking()
                .Where(x => (x.ScreenId == sid || x.ScreenCode == sid) && x.WidgetId == wid);
            if (from.HasValue) q = q.Where(x => x.StartAt >= from.Value);
            if (to.HasValue) q = q.Where(x => x.StartAt <= to.Value);
            return q.OrderByDescending(x => x.StartAt).Take(take).ToListAsync(ct);
        }

        public Task<List<BigScreenRecordSample>> ListSamplesAsync(long sessionId, CancellationToken ct = default)
        {
            if (sessionId <= 0) throw new ArgumentException("sessionId 非法");
            return _db.BigScreenRecordSamples.AsNoTracking()
                .Where(x => x.SessionId == sessionId)
                .OrderBy(x => x.ElapsedMs).ThenBy(x => x.Id)
                .Take(20000)
                .ToListAsync(ct);
        }

        public async Task DeleteSessionAsync(
            long id, string? screenId = null, string? widgetId = null, CancellationToken ct = default)
        {
            var entity = await _db.BigScreenRecordSessions.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("过程记录不存在");
            EnsureSessionBelongs(entity, screenId, widgetId);

            var samples = await _db.BigScreenRecordSamples.Where(x => x.SessionId == id).ToListAsync(ct);
            if (samples.Count > 0)
                _db.BigScreenRecordSamples.RemoveRange(samples);
            _db.BigScreenRecordSessions.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }

        public async Task DeleteSampleMomentAsync(
            long sessionId, DateTime sampledAt, int elapsedMs,
            string? screenId = null, string? widgetId = null, CancellationToken ct = default)
        {
            if (sessionId <= 0) throw new ArgumentException("sessionId 非法");
            var session = await _db.BigScreenRecordSessions.FirstOrDefaultAsync(x => x.Id == sessionId, ct)
                ?? throw new ArgumentException("过程记录会话不存在");
            EnsureSessionBelongs(session, screenId, widgetId);

            // 同一时刻可能有多路信号；时间戳精度到毫秒，允许 ±1ms 容差
            var fromAt = sampledAt.AddMilliseconds(-1);
            var toAt = sampledAt.AddMilliseconds(1);
            var samples = await _db.BigScreenRecordSamples
                .Where(x => x.SessionId == sessionId
                            && x.ElapsedMs == elapsedMs
                            && x.SampledAt >= fromAt
                            && x.SampledAt <= toAt)
                .ToListAsync(ct);
            if (samples.Count == 0)
                throw new ArgumentException("采样行不存在或已删除");

            _db.BigScreenRecordSamples.RemoveRange(samples);
            session.SampleCount = Math.Max(0, session.SampleCount - 1);
            await _db.SaveChangesAsync(ct);
        }

        private static void EnsureSessionBelongs(
            BigScreenRecordSession entity, string? screenId, string? widgetId)
        {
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
        }

        public async Task<object> CompareAsync(
            string screenId, string widgetId,
            DateTime? from, DateTime? to, int limit, CancellationToken ct = default)
        {
            var sessions = await ListSessionsAsync(screenId, widgetId, from, to, Math.Clamp(limit, 1, 200), ct);
            var ids = sessions.Select(s => s.Id).ToList();
            if (ids.Count == 0)
            {
                return new { sessions = Array.Empty<object>() };
            }

            var samples = await _db.BigScreenRecordSamples.AsNoTracking()
                .Where(x => ids.Contains(x.SessionId))
                .OrderBy(x => x.ElapsedMs)
                .Take(40000)
                .ToListAsync(ct);
            var bySession = samples.GroupBy(x => x.SessionId).ToDictionary(g => g.Key, g => g.ToList());

            var payload = sessions.Select(s =>
            {
                bySession.TryGetValue(s.Id, out var pts);
                pts ??= new List<BigScreenRecordSample>();
                return new
                {
                    id = s.Id,
                    startAt = s.StartAt,
                    endAt = s.EndAt,
                    durationMs = s.DurationMs,
                    sampleCount = s.SampleCount,
                    status = s.Status,
                    closeReason = s.CloseReason,
                    avg = ParseDict(s.AvgJson),
                    last = ParseDict(s.LastJson),
                    points = pts.Select(p => new
                    {
                        elapsedMs = p.ElapsedMs,
                        numericValue = p.NumericValue ?? TryParseNumber(p.RawValue),
                        rawValue = p.RawValue,
                        deviceName = p.DeviceName,
                        signalName = p.SignalName
                    }).ToList()
                };
            }).ToList();

            return new { sessions = payload };
        }

        public async Task<object> ListSampleRowsAsync(
            string screenId, string widgetId, DateTime? from, DateTime? to, int limit, CancellationToken ct = default)
        {
            var take = Math.Clamp(limit <= 0 ? 200 : limit, 1, 2000);
            var columns = await LoadWidgetColumnsAsync(screenId, widgetId, ct);
            var conditional = columns.Where(c =>
                string.Equals(c.Kind, "conditional", StringComparison.OrdinalIgnoreCase)).ToList();
            var serverTimeCols = RecordColumnResolver.ServerDateTimeOnly(columns);

            // 取足够会话，再按采样透视截取最新 take 行
            var sessions = await ListSessionsAsync(screenId, widgetId, from, to, Math.Min(80, Math.Max(10, take / 5 + 5)), ct);
            if (sessions.Count == 0)
                return new { rows = Array.Empty<object>(), columns };

            var ids = sessions.Select(s => s.Id).ToList();
            var samples = await _db.BigScreenRecordSamples.AsNoTracking()
                .Where(x => ids.Contains(x.SessionId))
                .OrderByDescending(x => x.SampledAt)
                .Take(take * 20)
                .ToListAsync(ct);

            var sessionMap = sessions.ToDictionary(s => s.Id);
            var groups = samples
                .GroupBy(x => new { x.SessionId, x.SampledAt, x.ElapsedMs })
                .Select(g =>
                {
                    var first = g.OrderBy(x => x.Id).First();
                    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in g)
                    {
                        var key = $"{p.DeviceName}/{p.SignalName}";
                        values[key] = p.RawValue ?? (p.NumericValue?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
                    }

                    var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var col in conditional)
                    {
                        var colId = string.IsNullOrWhiteSpace(col.Id) ? col.Label : col.Id;
                        resolved[colId] = RecordColumnResolver.Resolve(col, values) ?? "";
                    }

                    // 服务器当前时间：按该帧采样时刻转采集机本地时间
                    var serverText = RecordColumnResolver.FormatServerNow(first.SampledAt.ToLocalTime());
                    foreach (var col in serverTimeCols)
                    {
                        var colId = RecordColumnResolver.ColumnStorageId(col);
                        if (string.IsNullOrWhiteSpace(colId)) continue;
                        resolved[colId] = serverText;
                    }

                    sessionMap.TryGetValue(first.SessionId, out var sess);
                    return new
                    {
                        sessionId = first.SessionId,
                        sampledAt = first.SampledAt,
                        elapsedMs = first.ElapsedMs,
                        sessionStartAt = sess?.StartAt,
                        sessionStatus = sess?.Status,
                        values,
                        resolved
                    };
                })
                .OrderByDescending(r => r.sampledAt)
                .Take(take)
                .ToList();

            return new { rows = groups, columns };
        }

        private async Task<List<BigScreenRecordColumnSpec>> LoadWidgetColumnsAsync(
            string screenId, string widgetId, CancellationToken ct)
        {
            var sid = (screenId ?? "").Trim();
            var wid = (widgetId ?? "").Trim();

            // 子前端：screenId = sf:{code} 或直接 code
            var sfCode = sid.StartsWith("sf:", StringComparison.OrdinalIgnoreCase)
                ? sid[3..].Trim()
                : sid;
            if (!string.IsNullOrWhiteSpace(sfCode))
            {
                var console = await _db.SubFrontends.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Code == sfCode, ct);
                if (console != null && !string.IsNullOrWhiteSpace(console.LayoutJson))
                {
                    var fromSf = TryLoadColumnsFromSubFrontend(console.LayoutJson, wid);
                    if (fromSf != null) return fromSf;
                }
            }

            var screen = await _db.BigScreens.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id.ToString() == sid || x.Code == sid, ct);
            if (screen == null || string.IsNullOrWhiteSpace(screen.LayoutJson))
                return new List<BigScreenRecordColumnSpec>();

            try
            {
                using var doc = JsonDocument.Parse(screen.LayoutJson);
                if (!doc.RootElement.TryGetProperty("widgets", out var widgets) || widgets.ValueKind != JsonValueKind.Array)
                    return new List<BigScreenRecordColumnSpec>();
                foreach (var w in widgets.EnumerateArray())
                {
                    var id = w.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (!string.Equals(id, wid, StringComparison.OrdinalIgnoreCase)) continue;
                    var props = w.TryGetProperty("props", out var p) ? p : default;
                    var binding = w.TryGetProperty("binding", out var b) ? b : default;
                    var fallbackDevice = "";
                    if (binding.ValueKind == JsonValueKind.Object && binding.TryGetProperty("deviceName", out var bd))
                        fallbackDevice = bd.GetString() ?? "";
                    return RecordColumnResolver.ParseColumns(props, fallbackDevice);
                }
            }
            catch
            {
                /* ignore */
            }

            return new List<BigScreenRecordColumnSpec>();
        }

        private static List<BigScreenRecordColumnSpec>? TryLoadColumnsFromSubFrontend(string layoutJson, string widgetId)
        {
            try
            {
                using var doc = JsonDocument.Parse(layoutJson);
                foreach (var w in BigScreenRecordEngine.EnumerateSubFrontendWidgets(doc.RootElement))
                {
                    var id = w.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (!string.Equals(id, widgetId, StringComparison.OrdinalIgnoreCase)) continue;
                    var props = w.TryGetProperty("props", out var p) && p.ValueKind == JsonValueKind.Object ? p : w;
                    var fallbackDevice = "";
                    if (props.TryGetProperty("deviceName", out var dn))
                        fallbackDevice = dn.GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(fallbackDevice) && props.TryGetProperty("openDeviceName", out var od))
                        fallbackDevice = od.GetString() ?? "";
                    return RecordColumnResolver.ParseColumns(props, fallbackDevice);
                }
            }
            catch
            {
                /* ignore */
            }
            return null;
        }

        private static Dictionary<string, string>? ParseDict(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            }
            catch
            {
                try
                {
                    var nums = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                    if (nums == null) return null;
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in nums)
                        map[kv.Key] = kv.Value.ToString();
                    return map;
                }
                catch
                {
                    return null;
                }
            }
        }

        internal static double? TryParseNumber(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            if (s.Equals("true", StringComparison.OrdinalIgnoreCase)
                || s.Equals("on", StringComparison.OrdinalIgnoreCase)
                || s.Equals("yes", StringComparison.OrdinalIgnoreCase))
                return 1;
            if (s.Equals("false", StringComparison.OrdinalIgnoreCase)
                || s.Equals("off", StringComparison.OrdinalIgnoreCase)
                || s.Equals("no", StringComparison.OrdinalIgnoreCase))
                return 0;
            if (double.TryParse(s, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var n))
                return n;
            return null;
        }
    }
}
