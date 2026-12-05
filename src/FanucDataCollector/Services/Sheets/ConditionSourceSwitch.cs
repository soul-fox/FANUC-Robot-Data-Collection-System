using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.Sheets
{
    /// <summary>
    /// 驱动信号当前值 → 完整来源切换。
    /// 旧格式仅 {when,key}：仍表示沿用列默认 SourceType，仅切换属性键。
    /// 新格式可在规则上挂 match（可嵌套与/或/非树），此时不依赖外层 switchSignalId。
    /// 例：A=1 &amp;&amp; (B=x || B=y) →
    /// { "op":"and", "items":[ {signal,A,1}, { "op":"or", "items":[ {B,x}, {B,y} ] } ] }
    /// </summary>
    public class SourceKeyRuleDto
    {
        public string When { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string? SourceType { get; set; }
        public long? SignalConfigId { get; set; }

        /// <summary>多信号组合匹配（可嵌套）；有有效叶子时优先于 When+外层驱动信号</summary>
        public SourceMatchNodeDto? Match { get; set; }
    }

    /// <summary>
    /// 匹配树节点：叶子=信号比较；含子 items 则为与/或分组（可嵌套）。
    /// </summary>
    public class SourceMatchNodeDto
    {
        /// <summary>and | or（仅分组）</summary>
        public string? Op { get; set; }

        /// <summary>子节点；非空则视为分组</summary>
        public List<SourceMatchNodeDto>? Items { get; set; }

        public long? SignalConfigId { get; set; }
        public string? Value { get; set; }

        /// <summary>叶子：信号≠值；分组：对整组结果取反</summary>
        public bool Not { get; set; }
    }

    /// <summary>兼容旧命名：根节点即 Match</summary>
    public class SourceMatchGroupDto : SourceMatchNodeDto
    {
    }

    public static class ConditionSourceSwitch
    {
        private const int MaxMatchDepth = 8;

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static long? NormalizeSignalId(long? id)
            => id is > 0 ? id : null;

        public static long? NormalizeSignalId(string? sourceType, long? id)
            => NormalizeSignalId(id);

        public static string? Serialize(string? sourceType, long? signalId, IEnumerable<SourceKeyRuleDto>? rules)
        {
            var list = (rules ?? Array.Empty<SourceKeyRuleDto>())
                .Where(IsPersistableRule)
                .Select(NormalizeRuleForPersist)
                .ToList();
            if (list.Count == 0) return null;

            var needsDrive = list.Any(r => !HasValidMatch(r));
            if (needsDrive && NormalizeSignalId(signalId) == null)
                return null;

            return JsonSerializer.Serialize(list, JsonOpts);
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
            if (string.IsNullOrWhiteSpace(map)) return string.Empty;
            // 规范化 JSON，避免「请求侧重序列化」与「库内原文」字面不一致导致唯一性误判
            var canonical = CanonicalMapJson(map) ?? map.Trim();
            if (string.IsNullOrWhiteSpace(canonical)) return string.Empty;
            if (signalId is > 0) return $"|sw:{signalId}:{canonical}";
            return $"|swm:{canonical}";
        }

        /// <summary>将 SourceKeyMap JSON 规范为与 Serialize 一致的形式，供签名比较。</summary>
        public static string? CanonicalMapJson(string? map)
        {
            if (string.IsNullOrWhiteSpace(map)) return null;
            var rules = Deserialize(map)
                .Where(IsPersistableRule)
                .Select(NormalizeRuleForPersist)
                .ToList();
            if (rules.Count == 0) return null;
            return JsonSerializer.Serialize(rules, JsonOpts);
        }

        public static bool TryResolveSource(
            string? fallbackSourceType,
            string? fallbackAttributeKey,
            long? fallbackSignalConfigId,
            long? switchSignalId,
            string? mapJson,
            IReadOnlyDictionary<long, string> signalValues,
            out string sourceType,
            out string attributeKey,
            out long? signalConfigId)
        {
            sourceType = string.IsNullOrWhiteSpace(fallbackSourceType)
                ? "ProductAttribute"
                : fallbackSourceType.Trim();
            attributeKey = (fallbackAttributeKey ?? string.Empty).Trim();
            signalConfigId = fallbackSignalConfigId is > 0 ? fallbackSignalConfigId : null;

            if (string.IsNullOrWhiteSpace(mapJson))
                return IsResolvedOk(sourceType, attributeKey, signalConfigId);

            var rules = Deserialize(mapJson);
            if (rules.Count == 0)
                return IsResolvedOk(sourceType, attributeKey, signalConfigId);

            var hasAnyMatchRule = rules.Any(HasValidMatch);
            var hasAnyLegacyRule = rules.Any(r => !HasValidMatch(r) && !string.IsNullOrWhiteSpace(r.When));

            string? driveNorm = null;
            var canEvalLegacy = false;
            if (hasAnyLegacyRule)
            {
                // 驱动信号未配/未读到：无法判定 When → 回退列默认来源（不硬失败）
                if (switchSignalId is > 0
                    && signalValues.TryGetValue(switchSignalId.Value, out var actual))
                {
                    driveNorm = NormalizeToken(actual);
                    canEvalLegacy = true;
                }
            }
            else if (!hasAnyMatchRule)
            {
                return IsResolvedOk(sourceType, attributeKey, signalConfigId);
            }

            foreach (var rule in rules)
            {
                bool hit;
                if (HasValidMatch(rule))
                {
                    hit = EvaluateNode(rule.Match!, signalValues, 0);
                }
                else if (canEvalLegacy)
                {
                    hit = TokenEquals(rule.When, driveNorm);
                }
                else
                {
                    continue;
                }

                if (!hit) continue;

                if (!string.IsNullOrWhiteSpace(rule.SourceType))
                    sourceType = rule.SourceType.Trim();
                attributeKey = (rule.Key ?? string.Empty).Trim();
                signalConfigId = rule.SignalConfigId is > 0 ? rule.SignalConfigId : null;
                if (string.Equals(sourceType, "Signal", StringComparison.OrdinalIgnoreCase)
                    && signalConfigId is not > 0
                    && fallbackSignalConfigId is > 0
                    && string.IsNullOrWhiteSpace(rule.SourceType))
                {
                    signalConfigId = fallbackSignalConfigId;
                }
                return IsResolvedOk(sourceType, attributeKey, signalConfigId);
            }

            // 规则未命中或驱动信号不可用：回退列默认 SourceType/AttributeKey/Signal
            return IsResolvedOk(sourceType, attributeKey, signalConfigId);
        }

        public static bool TryResolveKey(
            string? fallback,
            long? switchSignalId,
            string? mapJson,
            IReadOnlyDictionary<long, string> signalValues,
            out string key)
        {
            if (!TryResolveSource(
                    "ProductAttribute",
                    fallback,
                    null,
                    switchSignalId,
                    mapJson,
                    signalValues,
                    out var sourceType,
                    out key,
                    out _))
            {
                return false;
            }

            if (string.Equals(sourceType, "Signal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sourceType, "Sheet", StringComparison.OrdinalIgnoreCase))
            {
                key = string.Empty;
                return false;
            }

            return key.Length > 0;
        }

        public static void CollectRuleSignalIds(string? mapJson, ICollection<long> into)
        {
            if (into == null || string.IsNullOrWhiteSpace(mapJson)) return;
            foreach (var rule in Deserialize(mapJson))
            {
                if (string.Equals(rule.SourceType, "Signal", StringComparison.OrdinalIgnoreCase)
                    && rule.SignalConfigId is > 0)
                {
                    into.Add(rule.SignalConfigId.Value);
                }

                CollectMatchSignalIds(rule.Match, into);
            }
        }

        public static void CollectMatchSignalIds(SourceMatchNodeDto? node, ICollection<long> into)
        {
            if (node == null || into == null) return;
            if (IsGroup(node))
            {
                foreach (var child in node.Items!)
                    CollectMatchSignalIds(child, into);
                return;
            }

            if (node.SignalConfigId is > 0)
                into.Add(node.SignalConfigId.Value);
        }

        public static bool HasValidMatch(SourceKeyRuleDto? rule)
            => rule?.Match != null && CountValidLeaves(rule.Match, 0) > 0;

        public static bool EvaluateMatch(
            SourceMatchNodeDto group,
            IReadOnlyDictionary<long, string> signalValues)
            => EvaluateNode(group, signalValues, 0);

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

        /// <summary>含子 items 则视为分组（兼容旧扁平原子列表）。</summary>
        public static bool IsGroup(SourceMatchNodeDto? n)
            => n?.Items != null;

        private static bool EvaluateNode(
            SourceMatchNodeDto node,
            IReadOnlyDictionary<long, string> signalValues,
            int depth)
        {
            if (depth > MaxMatchDepth) return false;

            bool result;
            if (IsGroup(node))
            {
                var children = (node.Items ?? new List<SourceMatchNodeDto>())
                    .Where(c => CountValidLeaves(c, depth + 1) > 0)
                    .ToList();
                if (children.Count == 0) return false;

                var isOr = string.Equals((node.Op ?? "and").Trim(), "or", StringComparison.OrdinalIgnoreCase);
                if (isOr)
                {
                    result = false;
                    foreach (var c in children)
                    {
                        if (EvaluateNode(c, signalValues, depth + 1))
                        {
                            result = true;
                            break;
                        }
                    }
                }
                else
                {
                    result = true;
                    foreach (var c in children)
                    {
                        if (!EvaluateNode(c, signalValues, depth + 1))
                        {
                            result = false;
                            break;
                        }
                    }
                }
            }
            else
            {
                if (node.SignalConfigId is not > 0 || string.IsNullOrWhiteSpace(node.Value))
                    return false;
                if (!signalValues.TryGetValue(node.SignalConfigId.Value, out var actual))
                    return false;
                result = TokenEquals(node.Value, actual);
            }

            return node.Not ? !result : result;
        }

        private static int CountValidLeaves(SourceMatchNodeDto? node, int depth)
        {
            if (node == null || depth > MaxMatchDepth) return 0;
            if (IsGroup(node))
            {
                var n = 0;
                foreach (var c in node.Items!)
                    n += CountValidLeaves(c, depth + 1);
                return n;
            }

            return node.SignalConfigId is > 0 && !string.IsNullOrWhiteSpace(node.Value) ? 1 : 0;
        }

        private static SourceMatchNodeDto? NormalizeNodeForPersist(SourceMatchNodeDto? node, int depth)
        {
            if (node == null || depth > MaxMatchDepth) return null;

            if (IsGroup(node))
            {
                var kids = new List<SourceMatchNodeDto>();
                foreach (var c in node.Items!)
                {
                    var nc = NormalizeNodeForPersist(c, depth + 1);
                    if (nc != null) kids.Add(nc);
                }
                if (kids.Count == 0) return null;
                // 单子节点且无取反时可拍平，但保留结构便于 UI 还原；仅当单子且同为原子时仍保留分组
                return new SourceMatchNodeDto
                {
                    Op = string.Equals((node.Op ?? "and").Trim(), "or", StringComparison.OrdinalIgnoreCase)
                        ? "or"
                        : "and",
                    Not = node.Not,
                    Items = kids
                };
            }

            if (node.SignalConfigId is not > 0 || string.IsNullOrWhiteSpace(node.Value))
                return null;

            return new SourceMatchNodeDto
            {
                SignalConfigId = node.SignalConfigId,
                Value = NormalizeToken(node.Value),
                Not = node.Not
            };
        }

        private static SourceKeyRuleDto NormalizeRuleForPersist(SourceKeyRuleDto r)
        {
            SourceMatchNodeDto? match = null;
            if (HasValidMatch(r))
                match = NormalizeNodeForPersist(r.Match, 0);

            return new SourceKeyRuleDto
            {
                When = match != null ? string.Empty : NormalizeToken(r.When),
                Key = (r.Key ?? string.Empty).Trim(),
                SourceType = string.IsNullOrWhiteSpace(r.SourceType) ? null : r.SourceType.Trim(),
                SignalConfigId = r.SignalConfigId is > 0 ? r.SignalConfigId : null,
                Match = match
            };
        }

        private static bool IsPersistableRule(SourceKeyRuleDto r)
        {
            var hasMatch = HasValidMatch(r);
            if (!hasMatch && string.IsNullOrWhiteSpace(r.When)) return false;

            var st = (r.SourceType ?? string.Empty).Trim();
            if (string.Equals(st, "Signal", StringComparison.OrdinalIgnoreCase))
                return r.SignalConfigId is > 0;
            if (string.Equals(st, "Sheet", StringComparison.OrdinalIgnoreCase))
                return true;
            return !string.IsNullOrWhiteSpace(r.Key);
        }

        private static bool IsResolvedOk(string sourceType, string attributeKey, long? signalConfigId)
        {
            var st = (sourceType ?? string.Empty).Trim();
            if (string.Equals(st, "Signal", StringComparison.OrdinalIgnoreCase))
                return signalConfigId is > 0;
            if (string.Equals(st, "Sheet", StringComparison.OrdinalIgnoreCase))
                return true;
            return attributeKey.Length > 0;
        }
    }
}
