namespace FanucDataCollector.Services.Events.Actions
{
    /// <summary>可插拔规则动作；新模块只需注册 Handler，无需改引擎。</summary>
    public interface ITriggerActionHandler
    {
        string Type { get; }
        Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default);
    }
}
