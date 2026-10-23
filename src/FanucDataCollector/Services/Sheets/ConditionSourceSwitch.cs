using System.Globalization;
using System.Text.Json;

namespace FanucDataCollector.Services.Sheets
{
    /// <summary>信号当前值 → 工单/产品属性键。例如信号=1 用属性 A，信号=2 用属性 B。</summary>
    public class SourceKeyRuleDto
    {
        public string When { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
    }

    public static class ConditionSourceSwitch
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        public static long? NormalizeSignalId(string? sourceType, long? id)
        {
            var t = (sourceType ?? string.Empty).Trim();
            if (t is not ("ProductAttribute" or "WorkOrderAttribute")) return null;
            return id is > 0 ? id : null;
        }

        public static string? Serialize(string? sourceType, long? signalId, IEnumerable<SourceKeyRuleDto>? rules)
        {
            if (NormalizeSignalId(sourceType, signalId) == null) return null;
            var list = (rules ?? Array.Empty<SourceKeyRuleDto>())
                .Where(r => !string.IsNullOrWhiteSpace(r.When) && !string.IsNullOrWhiteSpace(r.Key))
                .Select(r => new SourceKeyRuleDto { When = NormalizeToken(r.When), Key = r.Key.Trim() })
                .ToList();
            return list.Count == 0 ? null : JsonSerializer.Serialize(list, JsonOpts);
        }

        public static List<SourceKeyRuleDto> Deserialize(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<SourceKeyRuleDto>();
            try
            {
                return JsonSerializer.Deserialize<List<SourceKeyRuleDto>>(json, JsonOpts) ?? new List<SourceKeyRuleDto>();
            }
            catch (JsonException)
            {
                return new List<SourceKeyRuleDto>();
            }
        }

        public static string SignaturePart(long? signalId, string? map)
        {
            if (signalId is not > 0 || string.IsNullOrWhiteSpace(map)) return string.Empty;
            return $"|sw:{signalId}:{map}";
        }

        /// <summary>
        /// 未配置切换时使用 fallback。已配置但读不到信号、或信号值没有对应属性时返回 false（该行不匹配）。
        /// </summary>
        public static bool TryResolveKey(
            string? fallback,
            long? switchSignalId,
            string? mapJson,
            IReadOnlyDictionary<long, string> signalValues,
            out string key)
        {
            key = (fallback ?? string.Empty).Trim();
            if (switchSignalId is not > 0 || string.IsNullOrWhiteSpace(mapJson))
                return key.Length > 0;

            if (!signalValues.TryGetValue(switchSignalId.Value, out var actual))
            {
                key = string.Empty;
                return false;
            }

            var norm = NormalizeToken(actual);
            foreach (var rule in Deserialize(mapJson))
            {
                if (!TokenEquals(rule.When, norm)) continue;
                key = (rule.Key ?? string.Empty).Trim();
                return key.Length > 0;
            }

            key = string.Empty;
            return false;
        }

        public static string NormalizeToken(string? raw)
        {
            var s = (raw ?? string.Empty).Trim();
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && Math.Abs(n - Math.Round(n)) < 1e-9)
                return ((long)Math.Round(n)).ToString(CultureInfo.InvariantCulture);
            return s;
        }

        public static bool TokenEquals(string? a, string? b)
            => string.Equals(NormalizeToken(a), NormalizeToken(b), StringComparison.OrdinalIgnoreCase);

        public static string FormatNumber(double v)
        {
            if (Math.Abs(v - Math.Round(v)) < 1e-9)
                return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            return v.ToString("G", CultureInfo.InvariantCulture);
        }
    }
}
