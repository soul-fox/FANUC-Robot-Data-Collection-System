using System.Collections.Concurrent;
using System.Globalization;

namespace FanucDataCollector.Services.Sheets
{
    /// <summary>
    /// 工艺/分段匹配时的「占位/无效」值。
    /// 出现在<strong>表/库期望侧</strong>时跳过该条件列（与焊接导入「占位符写成」一致，如 0/9999）。
    /// 实际输入为 null/空时见 <see cref="IsEmptyOrNull"/>：应对齐占位期望行，不得整列放行。
    /// 默认：空、null、0、9999；可用 Configure 追加。
    /// </summary>
    public static class MatchPlaceholder
    {
        private static readonly ConcurrentDictionary<string, byte> Tokens =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly object Gate = new();
        private static HashSet<double> NumericTokens = new() { 0d, 9999d };

        static MatchPlaceholder()
        {
            foreach (var t in DefaultTokens)
                Tokens[t] = 0;
        }

        public static IReadOnlyList<string> DefaultTokens { get; } = new[]
        {
            "",
            "null",
            "NULL",
            "None",
            "none",
            "-",
            "--",
            "0",
            "9999"
        };

        /// <summary>用配置覆盖/追加占位符（会重置为默认 + extras）。</summary>
        public static void Configure(IEnumerable<string>? extras)
        {
            lock (Gate)
            {
                Tokens.Clear();
                foreach (var t in DefaultTokens)
                    Tokens[t] = 0;

                var nums = new HashSet<double> { 0d, 9999d };
                if (extras != null)
                {
                    foreach (var raw in extras)
                    {
                        var s = (raw ?? "").Trim();
                        Tokens[s] = 0;
                        if (TryParseNumber(s, out var n))
                            nums.Add(n);
                    }
                }

                // 空串始终忽略
                Tokens[""] = 0;
                NumericTokens = nums;
            }
        }

        public static bool IsIgnored(string? raw)
        {
            var s = (raw ?? string.Empty).Trim();
            if (s.Length == 0) return true;
            if (Tokens.ContainsKey(s)) return true;
            if (TryParseNumber(s, out var n))
            {
                foreach (var token in NumericTokens)
                {
                    if (Math.Abs(n - token) < 1e-9)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 匹配输入侧为 null/空/"null" 等「无值」：应落到导入时「占位符写成」的行，而非跳过整列。
        /// 不含 0/9999（那些是已写入的占位原文替换结果，按普通值比较）。
        /// </summary>
        public static bool IsEmptyOrNull(string? raw)
        {
            if (raw == null) return true;
            var s = raw.Trim();
            if (s.Length == 0) return true;
            return s.Equals("null", StringComparison.OrdinalIgnoreCase)
                   || s.Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>数值侧占位（分段区间边界等慎用；属性 Equals 用 IsIgnored）。</summary>
        public static bool IsIgnoredNumber(double? value)
        {
            if (!value.HasValue) return true;
            foreach (var token in NumericTokens)
            {
                if (Math.Abs(value.Value - token) < 1e-9)
                    return true;
            }
            return false;
        }

        private static bool TryParseNumber(string s, out double n)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n)
                   || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out n);
        }
    }
}
