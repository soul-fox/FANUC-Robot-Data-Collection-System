using System.Text.Json;

namespace FanucDataCollector.Services.Events
{
    /// <summary>
    /// 规则 actions[] 执行入口（由 EventTriggerEngine 在 Purpose 成功后调用）。
    /// </summary>
    public interface ITriggerRuleActionExecutor
    {
        Task ExecuteAsync(TriggerActionContext context, CancellationToken ct = default);
    }
}

namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>
    /// 规则 actions[] 调度器：按 type 路由到已注册 Handler。
    /// Purpose 完成后调用；失败默认不回滚 Purpose。
    /// </summary>
    public class TriggerActionDispatcher : ITriggerRuleActionExecutor
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly IReadOnlyDictionary<string, ITriggerActionHandler> _handlers;
        private readonly ILogger<TriggerActionDispatcher> _logger;

        public TriggerActionDispatcher(
            IEnumerable<ITriggerActionHandler> handlers,
            ILogger<TriggerActionDispatcher> logger)
        {
            _handlers = handlers
                .GroupBy(h => h.Type, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            _logger = logger;
        }

        public async Task ExecuteAsync(TriggerActionContext context, CancellationToken ct = default)
        {
            var actions = ParseActions(context.Rule.Actions);
            if (actions.Count == 0) return;

            // 动作级 workOrderId 写入上下文，便于后续 UpdateEntity/NotifyUi 模板引用
            foreach (var a in actions)
            {
                var wo = ActionTemplateResolver.ResolveWorkOrderId(context, a);
                if (wo.HasValue && wo.Value > 0)
                {
                    context.WorkOrderId ??= wo;
                    break;
                }
            }

            _logger.LogInformation(
                "【规则动作】RuleId={RuleId} Device={Device} Signal={Signal} Count={Count} Handlers={Handlers}",
                context.Rule.Id, context.DeviceName, context.SignalName, actions.Count, _handlers.Count);

            foreach (var action in actions)
            {
                var type = (action.Type ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(type)) continue;

                try
                {
                    if (!_handlers.TryGetValue(type, out var handler))
                    {
                        _logger.LogWarning(
                            "【规则动作】未注册类型 {Type} RuleId={RuleId}（模块未开或未实现）",
                            type, context.Rule.Id);
                        continue;
                    }

                    var wo = ActionTemplateResolver.ResolveWorkOrderId(context, action);
                    if (wo.HasValue && wo.Value > 0)
                        context.WorkOrderId = wo;

                    await handler.ExecuteAsync(context, action, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "【规则动作】执行失败 RuleId={RuleId} Type={Type}",
                        context.Rule.Id, type);
                    if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning(
                            "【规则动作】互锁中断后续动作 RuleId={RuleId} FailedType={Type}",
                            context.Rule.Id, type);
                        break;
                    }
                }
            }
        }

        public static List<TriggerRuleAction> ParseActions(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<TriggerRuleAction>();
            try
            {
                var trimmed = json.Trim();
                if (trimmed.StartsWith('['))
                {
                    return JsonSerializer.Deserialize<List<TriggerRuleAction>>(trimmed, JsonOptions)
                           ?? new List<TriggerRuleAction>();
                }

                var single = JsonSerializer.Deserialize<TriggerRuleAction>(trimmed, JsonOptions);
                return single == null ? new List<TriggerRuleAction>() : new List<TriggerRuleAction> { single };
            }
            catch (Exception ex)
            {
                // 由调用方 logger 不可直接用；写控制台无意义。保留空列表但在静态场景难记日志——改由引擎侧。
                System.Diagnostics.Debug.WriteLine($"ParseActions failed: {ex.Message}");
                return new List<TriggerRuleAction>();
            }
        }
    }
}
