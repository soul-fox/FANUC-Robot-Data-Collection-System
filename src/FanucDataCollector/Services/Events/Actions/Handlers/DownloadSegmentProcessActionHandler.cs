using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Events.Attributes;
using FanucDataCollector.Services.SegmentProcessNs;
using Microsoft.AspNetCore.SignalR;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 信号②：消费 Ready 会话并按段序下发。
    /// 支持合并中间表补全暂存（本上下文 + 设备级其它动作串），写入匹配上下文供旁路/审计；
    /// 行匹配本身发生在 CollectSegmentGaps。
    /// 下发成功后再次推送 segmentProcess.match，便于子前端布局回填（采集事件可能早于页面打开）。
    /// </summary>
    public class DownloadSegmentProcessActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<DownloadSegmentProcessActionHandler> _logger;

        public DownloadSegmentProcessActionHandler(
            IServiceScopeFactory scopeFactory,
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<DownloadSegmentProcessActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _hub = hub;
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

            // 合并查表暂存（跨动作串：设备级缓存 + 本上下文）
            var useStaged = action.UseStagedFilters != false;
            if (useStaged)
            {
                var stagedNames = action.StagedFilterNames;
                var store = scope.ServiceProvider.GetService(typeof(IStagedFilterStore)) as IStagedFilterStore;
                var external = store?.Resolve(deviceName?.Trim() ?? "", stagedNames, null, libraryId);
                var merged = context.ResolveAttributesFrom(
                    action.AttributesFrom,
                    sheetId: null,
                    libraryId: libraryId,
                    mergeStagedFilters: true,
                    stagedFilterNames: stagedNames,
                    externalStaged: external);
                foreach (var kv in merged)
                    context.MatchAttributes[kv.Key] = kv.Value;
                _logger.LogInformation(
                    "【规则动作】DownloadSegmentProcess 已合并暂存 RuleId={RuleId} AttrCount={N} Names={Names}",
                    context.Rule.Id, merged.Count,
                    stagedNames == null || stagedNames.Count == 0
                        ? "(全部)"
                        : string.Join(",", stagedNames));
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

            // 下发成功后把会话命中明细再推一次，子前端自动筛选布局据此回填
            if (result.Matches is { Count: > 0 })
            {
                try
                {
                    var publish = new SegmentProcessCollectResult
                    {
                        Success = true,
                        Message = result.Message,
                        LibraryId = result.LibraryId ?? libraryId,
                        SessionId = result.SessionId,
                        Gaps = result.Gaps ?? new List<double>(),
                        Matches = result.Matches,
                        ComposedCommands = result.ComposedCommands,
                        ResolvedAttributes = context.MatchAttributes.Count > 0
                            ? new Dictionary<string, string>(context.MatchAttributes, StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    };
                    await ProcessMatchEventPublisher.PublishSegmentProcessAsync(
                        _hub, context, publish, deviceName?.Trim() ?? context.DeviceName,
                        publish.ResolvedAttributes, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "推送 segmentProcess.match（下发后回填）失败");
                }
            }

            _logger.LogInformation(
                "【规则动作】DownloadSegmentProcess 完成 RuleId={RuleId} Device={Device} Library={Lib} Session={Session}",
                context.Rule.Id, deviceName, libraryId, result.SessionId);
        }
    }
}
