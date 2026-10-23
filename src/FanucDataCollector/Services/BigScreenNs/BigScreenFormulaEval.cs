using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FanucDataCollector.Services.BigScreenNs
{
    internal static class BigScreenFormulaEval
    {
        private static readonly Regex Ident = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);
        private static readonly HashSet<string> Funcs = new(StringComparer.OrdinalIgnoreCase)
        {
            "abs", "min", "max", "round", "floor", "ceil", "sqrt", "pow"
        };

        public static double? Evaluate(string? expression, IReadOnlyDictionary<string, double> variables)
        {
            var raw = (expression ?? "").Trim();
            if (raw.Length == 0) return null;
            var expr = raw;
            foreach (var alias in variables.Keys.OrderByDescending(k => k.Length))
            {
                var val = variables[alias];
                expr = Regex.Replace(expr, $@"\b{Regex.Escape(alias)}\b",
                    val.ToString(CultureInfo.InvariantCulture), RegexOptions.IgnoreCase);
            }
            var tokens = Ident.Matches(expr).Select(m => m.Value).ToList();
            foreach (var t in tokens)
            {
                if (!Funcs.Contains(t)) return null;
            }
            if (!Regex.IsMatch(expr, @"^[0-9+\-*/().,\sA-Za-z_]+$")) return null;
            var js = expr;
            foreach (var fn in Funcs)
                js = Regex.Replace(js, $@"\b{fn}\s*\(", "Math." + fn + "(", RegexOptions.IgnoreCase);
            try
            {
                var table = new DataTable();
                // DataTable 不支持 Math.*，去掉函数时用 Compute；有函数则退回简单四则
                if (js.Contains("Math.", StringComparison.Ordinal))
                    return null;
                var obj = table.Compute(expr, "");
                var n = Convert.ToDouble(obj, CultureInfo.InvariantCulture);
                return double.IsFinite(n) ? n : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
