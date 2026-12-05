using System.Text.Json;
using FanucDataCollector.Services.Events.Attributes;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 字符拆分：从工单/信号/匹配上下文等取源串，按分隔符拆分，
    /// 写入 outputBag（默认 match）与 Vars，供后续 LookupEnrich 等引用。
    /// </summary>
    public class StringSplitActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<StringSplitActionHandler> _logger;

        public StringSplitActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<StringSplitActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "StringSplit";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var fromSource = FirstNonEmpty(action.FromSource, ExtString(action, "fromSource")) ?? "Match";
            var fromKey = FirstNonEmpty(action.FromKey, ExtString(action, "fromKey"));
            var fromBag = FirstNonEmpty(action.FromBag, ExtString(action, "fromBag"));
            var constValue = action.ConstValue ?? ExtString(action, "constValue");
            var delimiter = action.Delimiter ?? ExtString(action, "delimiter") ?? "";
            var outputKeys = (action.OutputKeys?.Count > 0
                    ? action.OutputKeys
                    : ExtStringList(action, "outputKeys"))
                ?.Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim())
                .ToList()
                ?? new List<string>();

            if (outputKeys.Count == 0)
                throw new InvalidOperationException("StringSplit：请配置 outputKeys（各段输出键名）");

            var maxParts = action.MaxParts ?? ExtInt(action, "maxParts");
            var trimParts = action.TrimParts ?? ExtBool(action, "trimParts") ?? true;
            var removeEmpty = action.RemoveEmpty ?? ExtBool(action, "removeEmpty") ?? false;
            var outputBag = string.IsNullOrWhiteSpace(action.OutputBag)
                ? ActionBagNames.Match
                : action.OutputBag.Trim();

            var mapping = new AttributeMappingItem
            {
                FromSource = fromSource,
                FromKey = fromKey,
                FromBag = fromBag,
                ConstValue = constValue
            };

            using var scope = _scopeFactory.CreateScope();
            var preferredDevice = ActionTemplateResolver.Resolve(action.DeviceName, context, action)?.Trim();
            if (string.IsNullOrEmpty(preferredDevice))
                preferredDevice = context.DeviceName;

            var raw = await AttributeMappingEngine.ResolveValueAsync(
                context, mapping, scope.ServiceProvider, ct, preferredDevice);

            if (string.IsNullOrEmpty(raw))
            {
                var label = string.Equals(fromSource, "Const", StringComparison.OrdinalIgnoreCase)
                    ? "固定值"
                    : $"{fromSource}.{fromKey}";
                var msg = $"StringSplit：源串为空（{label}）";
                _logger.LogWarning("【规则动作】{Msg} RuleId={RuleId}", msg, context.Rule.Id);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(msg);

                WriteParts(context, outputBag, outputKeys, Enumerable.Repeat("", outputKeys.Count).ToList());
                return;
            }

            var parts = SplitSource(raw, delimiter, maxParts, trimParts, removeEmpty);

            WriteParts(context, outputBag, outputKeys, parts);

            _logger.LogInformation(
                "【规则动作】StringSplit 完成 RuleId={RuleId} Source={Source}.{Key} Delim={Delim} Parts={Parts} Keys={Keys}",
                context.Rule.Id, fromSource, fromKey, delimiter, parts.Count, string.Join(",", outputKeys));
        }

        private static List<string> SplitSource(
            string raw,
            string delimiter,
            int? maxParts,
            bool trimParts,
            bool removeEmpty)
        {
            string[] chunks;
            if (string.IsNullOrEmpty(delimiter))
            {
                chunks = new[] { raw };
            }
            else if (maxParts is > 0)
            {
                chunks = raw.Split(new[] { delimiter }, maxParts.Value, StringSplitOptions.None);
            }
            else
            {
                chunks = raw.Split(new[] { delimiter }, StringSplitOptions.None);
            }

            IEnumerable<string> seq = chunks;
            if (trimParts)
                seq = seq.Select(s => (s ?? "").Trim());
            if (removeEmpty)
                seq = seq.Where(s => !string.IsNullOrEmpty(s));

            return seq.ToList();
        }

        private static void WriteParts(
            TriggerActionContext context,
            string outputBag,
            IReadOnlyList<string> outputKeys,
            IReadOnlyList<string> parts)
        {
            for (var i = 0; i < outputKeys.Count; i++)
            {
                var key = outputKeys[i];
                var value = i < parts.Count ? (parts[i] ?? "") : "";
                context.PutBagValue(outputBag, key, value);
                context.Vars[key] = value;
            }
        }

        private static string? FirstNonEmpty(params string?[] values)
        {
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v))
                    return v.Trim();
            }
            return null;
        }

        private static string? ExtString(TriggerRuleAction action, string name)
        {
            if (action.ExtensionData == null || !action.ExtensionData.TryGetValue(name, out var el))
                return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        }

        private static List<string>? ExtStringList(TriggerRuleAction action, string name)
        {
            if (action.ExtensionData == null || !action.ExtensionData.TryGetValue(name, out var el))
                return null;
            if (el.ValueKind != JsonValueKind.Array) return null;
            var list = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    list.Add(item.GetString() ?? "");
                else
                    list.Add(item.ToString());
            }
            return list;
        }

        private static int? ExtInt(TriggerRuleAction action, string name)
        {
            if (action.ExtensionData == null || !action.ExtensionData.TryGetValue(name, out var el))
                return null;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n))
                return n;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var p))
                return p;
            return null;
        }

        private static bool? ExtBool(TriggerRuleAction action, string name)
        {
            if (action.ExtensionData == null || !action.ExtensionData.TryGetValue(name, out var el))
                return null;
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
            if (el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString(), out var b))
                return b;
            return null;
        }
    }
}
