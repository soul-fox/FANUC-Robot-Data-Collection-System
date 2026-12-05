using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FanucDataCollector.Data.Entities;
using Microsoft.Extensions.Logging;

namespace FanucDataCollector.Services.WorkOrder
{
    /// <summary>
    /// 工单属性条件公式：当 when 满足时按 formula 计算并写入；不满足则保持原值。
    /// 公式中的适配键按「已知键最长优先」匹配，避免 端1D-端1d0 被误当成单个键名。
    /// </summary>
    public static class WorkOrderAttributeCompute
    {
        private static readonly Regex SafeExprRegex = new(
            @"^[\d\s.+\-*/()]+$",
            RegexOptions.Compiled);

        public sealed class ComputeWhen
        {
            public string Key { get; set; } = "";
            public string Op { get; set; } = "eq";
            public string Value { get; set; } = "";
        }

        public sealed class ComputeRule
        {
            public bool Enabled { get; set; }
            public ComputeWhen? When { get; set; }
            public string Formula { get; set; } = "";
        }

        /// <summary>
        /// 在入站属性上应用本类型启用的计算规则。
        /// 返回应落库的属性字典（条件不满足的计算属性会从入站中移除，以保持原值）。
        /// </summary>
        public static Dictionary<string, string> Apply(
            IReadOnlyList<WorkOrderAttributeDefinition> defs,
            IReadOnlyDictionary<string, string> existing,
            IReadOnlyDictionary<string, string> inbound,
            ILogger? logger = null)
        {
            var toWrite = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in inbound)
            {
                var canon = ResolveCanonicalKey(kv.Key, defs) ?? kv.Key;
                toWrite[canon] = kv.Value ?? "";
            }

            var working = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in existing)
            {
                var canon = ResolveCanonicalKey(kv.Key, defs) ?? kv.Key;
                working[canon] = kv.Value ?? "";
            }
            foreach (var kv in toWrite)
                working[kv.Key] = kv.Value ?? "";

            var computed = new List<(WorkOrderAttributeDefinition Def, ComputeRule Rule)>();
            foreach (var def in defs)
            {
                if (!TryParseRule(def.ComputeRuleJson, out var rule) || rule == null || !rule.Enabled)
                    continue;
                if (string.IsNullOrWhiteSpace(rule.Formula))
                    continue;
                computed.Add((def, rule));
            }

            if (computed.Count == 0)
            {
                var anyJson = defs.Count(d => !string.IsNullOrWhiteSpace(d.ComputeRuleJson));
                if (anyJson > 0)
                {
                    logger?.LogWarning(
                        "【工单属性计算】类型有 {JsonCount} 条含 compute_rule_json，但无启用且合法公式的规则（请检查 enabled/formula）",
                        anyJson);
                }
                return toWrite;
            }

            logger?.LogInformation(
                "【工单属性计算】开始求值 Rules={RuleCount} InboundKeys={Inbound} WorkingKeys={Working}",
                computed.Count,
                string.Join(",", toWrite.Keys),
                string.Join(",", working.Keys));

            var ordered = TopoSort(computed, defs, logger);
            foreach (var (def, rule) in ordered)
            {
                var key = def.AttributeKey;
                try
                {
                    if (!EvaluateWhen(rule.When, working, defs, out var whenReason))
                    {
                        logger?.LogInformation(
                            "【工单属性计算】条件未满足，保持原值 Key={Key} Reason={Reason}",
                            key, whenReason);
                        toWrite.Remove(key);
                        continue;
                    }

                    if (!TryEvaluateFormula(rule.Formula, working, defs, out var raw, out var err))
                    {
                        logger?.LogWarning(
                            "【工单属性计算】公式求值失败 Key={Key} Formula={Formula} Err={Err}",
                            key, rule.Formula, err);
                        toWrite.Remove(key);
                        continue;
                    }

                    var formatted = FormatByDataType(raw, def.DataType);
                    working[key] = formatted;
                    toWrite[key] = formatted;
                    logger?.LogInformation(
                        "【工单属性计算】已写入 Key={Key} Value={Value} Formula={Formula}",
                        key, formatted, rule.Formula);
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex,
                        "【工单属性计算】异常 Key={Key} Formula={Formula}",
                        key, rule.Formula);
                    toWrite.Remove(key);
                }
            }

            return toWrite;
        }

        public static bool TryParseRule(string? json, out ComputeRule? rule)
        {
            rule = null;
            if (string.IsNullOrWhiteSpace(json))
                return false;
            try
            {
                var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                rule = JsonSerializer.Deserialize<ComputeRule>(json, opt);
                return rule != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>将入站键解析为本类型规范适配键（精确优先，其次唯一忽略大小写）。</summary>
        public static string? ResolveCanonicalKey(string? key, IReadOnlyList<WorkOrderAttributeDefinition> defs)
        {
            var k = (key ?? "").Trim();
            if (k.Length == 0 || defs.Count == 0) return null;
            var exact = defs.FirstOrDefault(d => string.Equals(d.AttributeKey, k, StringComparison.Ordinal));
            if (exact != null) return exact.AttributeKey;
            var loose = defs
                .Where(d => string.Equals(d.AttributeKey, k, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.AttributeKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return loose.Count == 1 ? loose[0] : null;
        }

        private static bool TryGetWorkingValue(
            string key,
            IReadOnlyDictionary<string, string> working,
            IReadOnlyList<WorkOrderAttributeDefinition> defs,
            out string value)
        {
            value = "";
            var canon = ResolveCanonicalKey(key, defs) ?? key.Trim();
            if (working.TryGetValue(canon, out var v))
            {
                value = v ?? "";
                return true;
            }
            foreach (var kv in working)
            {
                if (string.Equals(kv.Key, canon, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value ?? "";
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 在公式中定位已知适配键（按长度降序，避免短键抢占长键；且不把减号吃进键名）。
        /// </summary>
        internal static List<(int Start, int Length, string Key)> FindKeyOccurrences(
            string formula,
            IEnumerable<string> knownKeys)
        {
            var src = formula ?? "";
            var ordered = knownKeys
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(k => k.Length)
                .ToList();
            var used = new bool[src.Length];
            var hits = new List<(int Start, int Length, string Key)>();

            foreach (var key in ordered)
            {
                var idx = 0;
                while (idx <= src.Length - key.Length)
                {
                    var found = src.IndexOf(key, idx, StringComparison.Ordinal);
                    if (found < 0) break;
                    var overlap = false;
                    for (var i = 0; i < key.Length; i++)
                    {
                        if (used[found + i])
                        {
                            overlap = true;
                            break;
                        }
                    }
                    if (!overlap)
                    {
                        for (var i = 0; i < key.Length; i++)
                            used[found + i] = true;
                        hits.Add((found, key.Length, key));
                    }
                    idx = found + key.Length;
                }
            }

            hits.Sort((a, b) => a.Start.CompareTo(b.Start));
            return hits;
        }

        internal static IEnumerable<string> ExtractFormulaKeys(
            string formula,
            IReadOnlyList<WorkOrderAttributeDefinition> defs)
        {
            var keys = defs.Select(d => d.AttributeKey);
            foreach (var hit in FindKeyOccurrences(formula, keys))
                yield return hit.Key;
        }

        private static List<(WorkOrderAttributeDefinition Def, ComputeRule Rule)> TopoSort(
            List<(WorkOrderAttributeDefinition Def, ComputeRule Rule)> items,
            IReadOnlyList<WorkOrderAttributeDefinition> allDefs,
            ILogger? logger)
        {
            var byKey = items.ToDictionary(x => x.Def.AttributeKey, x => x, StringComparer.Ordinal);
            var deps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (def, rule) in items)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                if (rule.When != null && !string.IsNullOrWhiteSpace(rule.When.Key))
                {
                    var wk = ResolveCanonicalKey(rule.When.Key, allDefs) ?? rule.When.Key.Trim();
                    if (byKey.ContainsKey(wk))
                        set.Add(wk);
                }
                foreach (var refKey in ExtractFormulaKeys(rule.Formula, allDefs))
                {
                    var rk = ResolveCanonicalKey(refKey, allDefs) ?? refKey;
                    if (byKey.ContainsKey(rk) && !string.Equals(rk, def.AttributeKey, StringComparison.Ordinal))
                        set.Add(rk);
                }
                deps[def.AttributeKey] = set;
            }

            var result = new List<(WorkOrderAttributeDefinition, ComputeRule)>();
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);

            bool Visit(string key)
            {
                if (visited.Contains(key)) return true;
                if (!visiting.Add(key))
                {
                    logger?.LogWarning("【工单属性计算】检测到环依赖，已跳过 Key={Key}", key);
                    return false;
                }
                if (deps.TryGetValue(key, out var ds))
                {
                    foreach (var d in ds)
                    {
                        if (!Visit(d))
                        {
                            visiting.Remove(key);
                            return false;
                        }
                    }
                }
                visiting.Remove(key);
                visited.Add(key);
                if (byKey.TryGetValue(key, out var item))
                    result.Add(item);
                return true;
            }

            foreach (var key in byKey.Keys)
                Visit(key);

            return result;
        }

        private static bool EvaluateWhen(
            ComputeWhen? when,
            IReadOnlyDictionary<string, string> working,
            IReadOnlyList<WorkOrderAttributeDefinition> defs,
            out string reason)
        {
            reason = "";
            if (when == null || string.IsNullOrWhiteSpace(when.Key))
            {
                reason = "无条件";
                return true;
            }

            var leftKey = when.Key.Trim();
            TryGetWorkingValue(leftKey, working, defs, out var leftRaw);
            leftRaw ??= "";
            var rightRaw = when.Value ?? "";
            var op = (when.Op ?? "eq").Trim().ToLowerInvariant();

            bool ok;
            if (decimal.TryParse(leftRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var ln)
                && decimal.TryParse(rightRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var rn))
            {
                ok = op switch
                {
                    "eq" or "==" or "=" => ln == rn,
                    "ne" or "!=" or "<>" => ln != rn,
                    "gt" or ">" => ln > rn,
                    "gte" or ">=" => ln >= rn,
                    "lt" or "<" => ln < rn,
                    "lte" or "<=" => ln <= rn,
                    _ => string.Equals(leftRaw.Trim(), rightRaw.Trim(), StringComparison.Ordinal)
                };
            }
            else
            {
                var cmp = string.Compare(leftRaw.Trim(), rightRaw.Trim(), StringComparison.Ordinal);
                ok = op switch
                {
                    "eq" or "==" or "=" => cmp == 0,
                    "ne" or "!=" or "<>" => cmp != 0,
                    "gt" or ">" => cmp > 0,
                    "gte" or ">=" => cmp >= 0,
                    "lt" or "<" => cmp < 0,
                    "lte" or "<=" => cmp <= 0,
                    _ => cmp == 0
                };
            }

            reason = ok
                ? $"满足 {leftKey}({leftRaw}) {op} {rightRaw}"
                : $"不满足 {leftKey}({leftRaw}) {op} {rightRaw}";
            return ok;
        }

        private static bool TryEvaluateFormula(
            string formula,
            IReadOnlyDictionary<string, string> working,
            IReadOnlyList<WorkOrderAttributeDefinition> defs,
            out decimal result,
            out string? error)
        {
            result = 0;
            error = null;
            var src = (formula ?? "").Trim();
            if (src.Length == 0)
            {
                error = "公式为空";
                return false;
            }

            var knownKeys = defs.Select(d => d.AttributeKey).ToList();
            var hits = FindKeyOccurrences(src, knownKeys);
            var sb = new StringBuilder();
            var pos = 0;
            foreach (var hit in hits)
            {
                if (hit.Start > pos)
                    sb.Append(src, pos, hit.Start - pos);

                if (!TryGetWorkingValue(hit.Key, working, defs, out var raw) || string.IsNullOrWhiteSpace(raw))
                {
                    error = $"属性「{hit.Key}」无值，无法计算（请确认 JSON/映射已写入该适配键）";
                    return false;
                }
                if (!decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var num)
                    && !decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out num))
                {
                    error = $"属性「{hit.Key}」值「{raw}」不是数字";
                    return false;
                }
                // 负数加括号，避免 10+-3 之类歧义
                if (num < 0)
                    sb.Append('(').Append(num.ToString(CultureInfo.InvariantCulture)).Append(')');
                else
                    sb.Append(num.ToString(CultureInfo.InvariantCulture));

                pos = hit.Start + hit.Length;
            }
            if (pos < src.Length)
                sb.Append(src, pos, src.Length - pos);

            var expr = sb.ToString();
            // 去掉空白后再校验：只允许数字与四则运算
            var compact = Regex.Replace(expr, @"\s+", "");
            if (!SafeExprRegex.IsMatch(compact))
            {
                error =
                    $"公式替换后仍含非法内容「{expr}」。请确认适配键写全（如 端1D、端1d0），减号两侧为属性键或数字";
                return false;
            }
            if (string.IsNullOrWhiteSpace(compact))
            {
                error = "公式为空";
                return false;
            }

            try
            {
                var obj = new DataTable().Compute(compact, null);
                if (obj == null || obj == DBNull.Value)
                {
                    error = "公式结果为空";
                    return false;
                }
                result = Convert.ToDecimal(obj, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string FormatByDataType(decimal value, string? dataType)
        {
            var dt = (dataType ?? "string").Trim().ToLowerInvariant();
            if (dt is "int" or "integer" or "long")
                return ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
            if (dt is "decimal" or "double" or "float" or "number")
                return value.ToString("0.##########", CultureInfo.InvariantCulture);
            return value.ToString("0.##########", CultureInfo.InvariantCulture);
        }
    }
}
