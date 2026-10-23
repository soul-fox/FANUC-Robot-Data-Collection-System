using FanucDataCollector.Services.SegmentProcessNs;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>信号②：消费 Ready 会话并按段序下发</summary>
    public class DownloadSegmentProcessActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<DownloadSegmentProcessActionHandler> _logger;

        public DownloadSegmentProcessActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<DownloadSegmentProcessActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "DownloadSegmentProcess";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<ISegmentProcessService>();

            var deviceName = ActionTemplateResolver.ResolveDeviceName(
                context, action, action.DeviceName, action.DeviceScope);

            long? sessionId = null;
            if (context.Vars.TryGetValue("segmentSessionId", out var sid)
                && long.TryParse(sid, out var parsed))
            {
                sessionId = parsed;
            }

            long? libraryId = action.LibraryId;
            if (libraryId is null or <= 0
                && action.ExtensionData != null
                && action.ExtensionData.TryGetValue("libraryId", out var libEl)
                && libEl.TryGetInt64(out var lid))
            {
                libraryId = lid;
            }

            var result = await svc.DownloadReadyAsync(new SegmentProcessDownloadRequest
            {
                DeviceName = deviceName?.Trim() ?? string.Empty,
                SessionId = sessionId,
                LibraryId = libraryId,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} DownloadSegmentProcess"
            }, ct);

            if (!result.Success)
            {
                _logger.LogWarning(
                    "【规则动作】DownloadSegmentProcess 失败 RuleId={RuleId} Device={Device} Library={Lib} Msg={Msg}",
                    context.Rule.Id, deviceName, libraryId, result.Message);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(result.Message);
                return;
            }

            _logger.LogInformation(
                "【规则动作】DownloadSegmentProcess 完成 RuleId={RuleId} Device={Device} Library={Lib} Session={Session}",
                context.Rule.Id, deviceName, libraryId, result.SessionId);
        }
    }
}
