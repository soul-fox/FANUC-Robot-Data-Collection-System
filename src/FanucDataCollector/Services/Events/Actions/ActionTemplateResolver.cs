using System.Globalization;
using System.Text.RegularExpressions;

namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>简单模板：{{context.xxx}} / {{var.xxx}} / {{now}} / {{nowUtc}}</summary>
    public static class ActionTemplateResolver
    {
        private static readonly Regex TokenRegex = new(
            @"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}",
            RegexOptions.Compiled);

        public static string Resolve(string? template, TriggerActionContext context, TriggerRuleAction? action = null)
        {
            if (string.IsNullOrEmpty(template)) return template ?? string.Empty;
            if (!template.Contains("{{", StringComparison.Ordinal)) return template;

            return TokenRegex.Replace(template, m =>
            {
                var key = m.Groups[1].Value;
                return Lookup(key, context, action) ?? m.Value;
            });
        }

        /// <summary>
        /// 解析目标设备名：动作上的 deviceName/deviceScope 若为空字符串，回退到触发上下文设备。
        /// （Resolve 对空模板返回 ""，不能用 ?? 串联。）
        /// </summary>
        public static string ResolveDeviceName(
            TriggerActionContext context,
            TriggerRuleAction action,
            params string?[] preferred)
        {
            foreach (var raw in preferred)
            {
                var s = Resolve(raw, context, action)?.Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return context.DeviceName?.Trim() ?? string.Empty;
        }

        public static long? ResolveLong(string? template, TriggerActionContext context, TriggerRuleAction? action = null)
        {
            var s = Resolve(template, context, action)?.Trim();
            if (string.IsNullOrEmpty(s)) return null;
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                return v;
            return null;
        }

        public static decimal? ResolveDecimal(string? template, TriggerActionContext context, TriggerRuleAction? action = null)
        {
            var s = Resolve(template, context, action)?.Trim();
            if (string.IsNullOrEmpty(s)) return null;
            if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v))
                return v;
            return null;
        }

        public static double? ResolveDouble(string? template, TriggerActionContext context, TriggerRuleAction? action = null)
        {
            var s = Resolve(template, context, action)?.Trim();
            if (string.IsNullOrEmpty(s)) return null;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return v;
            return null;
        }

        public static long? ResolveWorkOrderId(TriggerActionContext context, TriggerRuleAction action)
        {
            if (!string.IsNullOrWhiteSpace(action.WorkOrderIdExpr))
                return ResolveLong(action.WorkOrderIdExpr, context, action);
            if (action.WorkOrderId.HasValue && action.WorkOrderId.Value > 0)
                return action.WorkOrderId;
            return context.WorkOrderId;
        }

        private static string? Lookup(string key, TriggerActionContext context, TriggerRuleAction? action)
        {
            if (string.Equals(key, "now", StringComparison.OrdinalIgnoreCase))
                return DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
            if (string.Equals(key, "nowUtc", StringComparison.OrdinalIgnoreCase))
                return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

            if (key.StartsWith("context.", StringComparison.OrdinalIgnoreCase))
            {
                var name = key["context.".Length..];
                return name.ToLowerInvariant() switch
                {
                    "devicename" => context.DeviceName,
                    "signalname" => context.SignalName,
                    "signalvalue" => context.SignalValue,
                    "productid" => context.ProductId?.ToString(CultureInfo.InvariantCulture),
                    "sessionid" => context.SessionId,
                    "workorderid" => context.WorkOrderId?.ToString(CultureInfo.InvariantCulture),
                    "ruleid" => context.Rule.Id.ToString(CultureInfo.InvariantCulture),
                    _ => context.Vars.TryGetValue(name, out var v) ? v : null
                };
            }

            if (key.StartsWith("var.", StringComparison.OrdinalIgnoreCase))
            {
                var name = key["var.".Length..];
                return context.Vars.TryGetValue(name, out var v) ? v : null;
            }

            if (key.StartsWith("action.", StringComparison.OrdinalIgnoreCase) && action != null)
            {
                var name = key["action.".Length..];
                return name.ToLowerInvariant() switch
                {
                    "workorderid" => action.WorkOrderId?.ToString(CultureInfo.InvariantCulture),
                    "recipeid" => action.RecipeId?.ToString(CultureInfo.InvariantCulture),
                    "producttypeid" => action.ProductTypeId?.ToString(CultureInfo.InvariantCulture),
                    "topic" => action.Topic,
                    "entity" => action.Entity,
                    _ => null
                };
            }

            return null;
        }
    }
}
