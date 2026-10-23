using System.Collections.Concurrent;
using System.Globalization;

namespace FanucDataCollector.Services.BigScreenNs
{
    /// <summary>
    /// 大屏边沿检测：断线/重连后禁止把「一直为 true」或上电抖动 false→true 当成上升沿。
    /// </summary>
    internal sealed class SignalEdgeState
    {
        public object? Value { get; set; }
        public object? PrevValue { get; set; }
        public DateTime UpdatedAt { get; set; }
        /// <summary>此时间之前忽略 rising/falling（建基准 + PLC 上电抖动）</summary>
        public DateTime? EdgesMutedUntil { get; set; }
        public DateTime? LastCountAt { get; set; }
    }

    internal static class SignalEdgeTracker
    {
        /// <summary>超过该间隔未更新，视为采集中断，重建基准（须大于常见轮询周期）。</summary>
        public const double ReseedGapMs = 8000;

        /// <summary>重建基准后静默边沿，覆盖 PLC 上电默认值→真实值抖动。</summary>
        public const double SettleMuteMs = 12000;

        public static SignalEdgeState Touch(
            ConcurrentDictionary<string, SignalEdgeState> map,
            string key,
            object? value,
            DateTime timestamp)
        {
            return map.AddOrUpdate(
                key,
                _ => new SignalEdgeState
                {
                    // 首次见到：以当前值为已稳定电平，避免冷启动 true 误报上升沿
                    Value = value,
                    PrevValue = value,
                    UpdatedAt = timestamp,
                    EdgesMutedUntil = timestamp.AddMilliseconds(SettleMuteMs)
                },
                (_, prev) =>
                {
                    var gapMs = (timestamp - prev.UpdatedAt).TotalMilliseconds;
                    if (gapMs > ReseedGapMs)
                    {
                        // 断线重连：当前值即为基准，settle 内禁止边沿（含 false→true 上电抖动）
                        prev.PrevValue = value;
                        prev.Value = value;
                        prev.UpdatedAt = timestamp;
                        prev.EdgesMutedUntil = timestamp.AddMilliseconds(SettleMuteMs);
                        return prev;
                    }

                    prev.PrevValue = prev.Value;
                    prev.Value = value;
                    prev.UpdatedAt = timestamp;
                    return prev;
                });
        }

        public static bool MatchEdge(
            string? edge,
            SignalEdgeState? last,
            object? current,
            List<string> onValues,
            DateTime at)
        {
            var mode = (edge ?? "rising").Trim().ToLowerInvariant();
            if (mode is "level")
                return IsOn(current, onValues);

            if (last == null)
                return false;

            // 首观察 / 断线重连 settle：禁止上升/下降沿
            if (last.EdgesMutedUntil.HasValue && at < last.EdgesMutedUntil.Value)
                return false;

            var prevOn = IsOn(last.PrevValue, onValues);
            var nowOn = IsOn(current, onValues);
            return mode switch
            {
                "falling" => prevOn && !nowOn,
                "valueequals" or "value" or "equals" => !prevOn && nowOn,
                _ => !prevOn && nowOn
            };
        }

        public static bool IsOn(object? value, List<string>? onValues)
        {
            var s = Convert.ToString(value)?.Trim().ToLowerInvariant() ?? "";
            if (s.Length == 0) return false;
            var list = (onValues != null && onValues.Count > 0
                    ? onValues
                    : new List<string> { "1", "true", "on", "yes" })
                .Select(v => v.Trim().ToLowerInvariant())
                .Where(v => v.Length > 0)
                .ToList();
            if (list.Contains(s)) return true;
            if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var n))
            {
                foreach (var v in list)
                {
                    if (double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var t)
                        && Math.Abs(t - n) < 1e-9)
                        return true;
                }
            }
            return false;
        }
    }
}
