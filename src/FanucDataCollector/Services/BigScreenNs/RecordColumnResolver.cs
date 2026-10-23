using System.Text.Json;

namespace FanucDataCollector.Services.BigScreenNs
{
    /// <summary>过程记录条件列：解析 when/then，以及从布局 JSON 提取列定义与采样依赖。</summary>
    public static class RecordColumnResolver
    {
        public static string ColKey(string columnId) => $"col:{columnId}";

        public static string SignalKey(string device, string signal) => $"{device}/{signal}";

        public static List<BigScreenRecordColumnSpec> ParseColumns(JsonElement props, string fallbackDevice)
        {
            var list = new List<BigScreenRecordColumnSpec>();
            if (props.ValueKind != JsonValueKind.Object) return list;
            if (!props.TryGetProperty("recordSignals", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;

            var idx = 0;
            foreach (var it in arr.EnumerateArray())
            {
                idx++;
                var kind = GetStr(it, "kind");
                if (string.IsNullOrWhiteSpace(kind)) kind = "signal";
                var id = GetStr(it, "id");
                if (string.IsNullOrWhiteSpace(id))
                    id = string.Equals(kind, "conditional", StringComparison.OrdinalIgnoreCase)
                        ? $"cond_{idx}"
                        : $"col_{idx}";

                var col = new BigScreenRecordColumnSpec
                {
                    Id = id,
                    Kind = kind,
                    Label = GetStr(it, "label"),
                    ComputeAvg = GetBool(it, "computeAvg")
                };

                if (string.Equals(kind, "signal", StringComparison.OrdinalIgnoreCase))
                {
                    var d = GetStr(it, "deviceName");
                    if (string.IsNullOrWhiteSpace(d)) d = fallbackDevice;
                    col.DeviceName = d;
                    col.SignalName = GetStr(it, "signalName");
                }
                else if (string.Equals(kind, "conditional", StringComparison.OrdinalIgnoreCase))
                {
                    col.Cases = ParseCases(it, fallbackDevice);
                }

                list.Add(col);
            }

            return list;
        }

        /// <summary>从列定义收集需要采样的 device/signal（含条件 when/then 引用）</summary>
        public static List<BigScreenRecordSignalSpec> CollectSampleTargets(
            List<BigScreenRecordColumnSpec> columns,
            string fallbackDevice)
        {
            var map = new Dictionary<string, BigScreenRecordSignalSpec>(StringComparer.OrdinalIgnoreCase);
            void Add(string device, string signal, string? label = null)
            {
                if (string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(signal)) return;
                var key = SignalKey(device, signal);
                if (map.ContainsKey(key)) return;
                map[key] = new BigScreenRecordSignalSpec
                {
                    DeviceName = device.Trim(),
                    SignalName = signal.Trim(),
                    Label = label ?? signal
                };
            }

            foreach (var col in columns)
            {
                if (string.Equals(col.Kind, "signal", StringComparison.OrdinalIgnoreCase))
                {
                    Add(col.DeviceName, col.SignalName, col.Label);
                    continue;
                }

                if (!string.Equals(col.Kind, "conditional", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var c in col.Cases)
                {
                    foreach (var w in c.When)
                        Add(string.IsNullOrWhiteSpace(w.DeviceName) ? fallbackDevice : w.DeviceName, w.SignalName);
                    if (string.Equals(c.Then.Type, "signal", StringComparison.OrdinalIgnoreCase))
                        Add(
                            string.IsNullOrWhiteSpace(c.Then.DeviceName) ? fallbackDevice : c.Then.DeviceName,
                            c.Then.SignalName ?? "");
                }
            }

            return map.Values.ToList();
        }

        public static List<BigScreenRecordColumnSpec> ConditionalOnly(List<BigScreenRecordColumnSpec> columns)
            => columns.Where(c => string.Equals(c.Kind, "conditional", StringComparison.OrdinalIgnoreCase)).ToList();

        public static List<BigScreenRecordColumnSpec> ServerDateTimeOnly(List<BigScreenRecordColumnSpec> columns)
            => columns.Where(c => string.Equals(c.Kind, "serverDateTime", StringComparison.OrdinalIgnoreCase)).ToList();

        /// <summary>采集服务器本地当前时间（与产量引擎 DateTime.Now 一致）</summary>
        public static string FormatServerNow(DateTime? at = null)
            => (at ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss");

        public static string ColumnStorageId(BigScreenRecordColumnSpec column)
            => string.IsNullOrWhiteSpace(column.Id) ? (column.Label ?? "") : column.Id;

        public static string? Resolve(BigScreenRecordColumnSpec column, IReadOnlyDictionary<string, string> values)
        {
            if (!string.Equals(column.Kind, "conditional", StringComparison.OrdinalIgnoreCase))
                return null;

            foreach (var c in column.Cases)
            {
                if (!MatchWhen(c.When, values)) continue;
                return ResolveThen(c.Then, values);
            }

            return null;
        }

        private static bool MatchWhen(List<RecordColumnWhenSpec> when, IReadOnlyDictionary<string, string> values)
        {
            if (when == null || when.Count == 0) return false;
            foreach (var w in when)
            {
                if (string.IsNullOrWhiteSpace(w.SignalName)) return false;
                var key = SignalKey(w.DeviceName, w.SignalName);
                values.TryGetValue(key, out var raw);
                var hit = ValueInList(raw, w.Values);
                var op = (w.Op ?? "eq").Trim().ToLowerInvariant();
                if (op is "neq" or "ne" or "notequals")
                {
                    if (hit) return false;
                }
                else if (!hit)
                {
                    return false;
                }
            }

            return true;
        }

        private static string? ResolveThen(RecordColumnThenSpec then, IReadOnlyDictionary<string, string> values)
        {
            if (then == null) return null;
            if (string.Equals(then.Type, "signal", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(then.SignalName)) return null;
                var key = SignalKey(then.DeviceName, then.SignalName);
                return values.TryGetValue(key, out var v) ? v : null;
            }

            return then.Text ?? "";
        }

        private static bool ValueInList(string? raw, List<string>? list)
        {
            var s = (raw ?? "").Trim().ToLowerInvariant();
            if (list == null || list.Count == 0) return false;
            var normalized = list.Select(v => (v ?? "").Trim().ToLowerInvariant()).Where(v => v.Length > 0).ToList();
            if (normalized.Contains(s)) return true;

            // bool 语义互通
            if (IsTruthy(s) && normalized.Any(IsTruthy)) return true;
            if (IsFalsy(s) && normalized.Any(IsFalsy)) return true;

            if (double.TryParse(s, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var n))
            {
                foreach (var v in normalized)
                {
                    if (double.TryParse(v, System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out var t)
                        && Math.Abs(t - n) < 1e-9)
                        return true;
                }
            }

            return false;
        }

        private static bool IsTruthy(string s) =>
            s is "1" or "true" or "on" or "yes";

        private static bool IsFalsy(string s) =>
            s is "0" or "false" or "off" or "no";

        public static List<RecordColumnCaseSpec> ParseCases(JsonElement col, string fallbackDevice)
        {
            var list = new List<RecordColumnCaseSpec>();
            if (!col.TryGetProperty("cases", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var c in arr.EnumerateArray())
            {
                var spec = new RecordColumnCaseSpec();
                if (c.TryGetProperty("when", out var whenArr) && whenArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var w in whenArr.EnumerateArray())
                    {
                        var d = GetStr(w, "deviceName");
                        if (string.IsNullOrWhiteSpace(d)) d = fallbackDevice;
                        spec.When.Add(new RecordColumnWhenSpec
                        {
                            DeviceName = d,
                            SignalName = GetStr(w, "signalName"),
                            Op = GetStr(w, "op"),
                            Values = GetStrList(w, "values")
                        });
                    }
                }

                if (c.TryGetProperty("then", out var thenEl) && thenEl.ValueKind == JsonValueKind.Object)
                {
                    var td = GetStr(thenEl, "deviceName");
                    if (string.IsNullOrWhiteSpace(td)) td = fallbackDevice;
                    spec.Then = new RecordColumnThenSpec
                    {
                        Type = string.IsNullOrWhiteSpace(GetStr(thenEl, "type")) ? "text" : GetStr(thenEl, "type"),
                        Text = GetStr(thenEl, "text"),
                        DeviceName = td,
                        SignalName = GetStr(thenEl, "signalName")
                    };
                }

                list.Add(spec);
            }

            return list;
        }

        private static string GetStr(JsonElement el, string name)
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return "";
            return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : v.ToString();
        }

        private static bool GetBool(JsonElement el, string name)
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return false;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            var s = v.ToString().Trim().ToLowerInvariant();
            return s is "true" or "1" or "yes";
        }

        private static List<string> GetStrList(JsonElement el, string name)
        {
            var list = new List<string>();
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var i in v.EnumerateArray())
            {
                var s = i.ValueKind == JsonValueKind.String ? i.GetString() : i.ToString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s!);
            }

            return list;
        }
    }
}
