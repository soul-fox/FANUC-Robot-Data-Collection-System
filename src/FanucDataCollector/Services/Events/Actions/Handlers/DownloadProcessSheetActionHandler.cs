using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.Sheets;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 按产品属性匹配「工艺参数表」并写入设备（新主路径，替代复杂配方下发）。
    /// </summary>
    public class DownloadProcessSheetActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<DownloadProcessSheetActionHandler> _logger;

        public DownloadProcessSheetActionHandler(
            IServiceScopeFactory scopeFactory,
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<DownloadProcessSheetActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _hub = hub;
            _logger = logger;
        }

        public string Type => "DownloadProcessSheet";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var sheets = scope.ServiceProvider.GetRequiredService<IProcessSheetService>();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();

            var deviceName = ActionTemplateResolver.ResolveDeviceName(
                context, action, action.DeviceName, action.DeviceScope);

            Dictionary<string, string>? attrs = null;
            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);

            if ((!workOrderId.HasValue || workOrderId.Value <= 0)
                && !context.ProductId.HasValue
                && context.MatchAttributes.Count == 0
                && action.UseRuleProduct)
            {
                workOrderId = await ActiveWorkOrderResolver.TryResolveAsync(db, deviceName, ct);
                if (workOrderId is > 0)
                {
                    context.WorkOrderId = workOrderId;
                    context.Vars["workOrderId"] = workOrderId.Value.ToString();
                    _logger.LogInformation(
                        "【规则动作】DownloadProcessSheet 自动绑定 Active 工单 Wo={Wo} Device={Device} RuleId={RuleId}",
                        workOrderId, deviceName, context.Rule.Id);
                }
            }

            if (context.MatchAttributes.Count > 0)
            {
                attrs = new Dictionary<string, string>(context.MatchAttributes, StringComparer.Ordinal);
            }
            else if (action.UseRuleProduct)
            {
                if (workOrderId.HasValue && workOrderId.Value > 0)
                {
                    attrs = await workOrders.GetAttributesAsync(workOrderId.Value, ct);
                }
                else if (context.ProductId.HasValue)
                {
                    var product = await db.Products.AsNoTracking()
                        .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                        .FirstOrDefaultAsync(p => p.Id == context.ProductId.Value, ct);
                    if (product != null)
                    {
                        attrs = product.AttributeValues
                            .Where(v => v.AttributeDefinition != null)
                            .ToDictionary(v => v.AttributeDefinition!.AttributeKey, v => v.AttributeValue ?? "");
                    }
                }
            }

            if ((attrs == null || attrs.Count == 0) && action.ExtensionData != null
                && action.ExtensionData.TryGetValue("attributes", out var attrEl)
                && attrEl.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in attrEl.EnumerateObject())
                    attrs[p.Name] = p.Value.ToString();
            }

            if (attrs == null || attrs.Count == 0)
            {
                _logger.LogWarning(
                    "【规则动作】DownloadProcessSheet 无匹配属性，跳过 RuleId={RuleId} Device={Device} Wo={Wo} Product={Product}",
                    context.Rule.Id, deviceName, workOrderId, context.ProductId);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "DownloadProcessSheet：缺少可用于匹配的属性（请先开工且工单有属性，或配置解析入口/合成条件）");
                return;
            }

            _logger.LogInformation(
                "【规则动作】DownloadProcessSheet 匹配入参 RuleId={RuleId} Device={Device} Wo={Wo} AttrCount={Count} Attrs={Attrs}",
                context.Rule.Id,
                deviceName,
                workOrderId,
                attrs.Count,
                string.Join("; ", attrs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")));

            var result = await sheets.DownloadAsync(new ProcessSheetMatchRequest
            {
                DeviceName = deviceName,
                SheetId = action.SheetId
                    ?? (action.ExtensionData != null
                        && action.ExtensionData.TryGetValue("sheetId", out var sheetEl)
                        && sheetEl.TryGetInt64(out var sid)
                            ? sid
                            : null),
                Attributes = attrs,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} {context.DeviceName}/{context.SignalName}",
                AllowUnconfiguredAddresses = false
            }, ct);

            if (!result.Success)
            {
                _logger.LogWarning(
                    "【规则动作】DownloadProcessSheet 失败 RuleId={RuleId} Device={Device} Msg={Msg} Attrs={Attrs}",
                    context.Rule.Id, deviceName, result.Message,
                    string.Join("; ", attrs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")));
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(result.Message ?? "工艺参数表下发失败");
                return;
            }

            try
            {
                await ProcessMatchEventPublisher.PublishProcessSheetAsync(_hub, context, result, deviceName, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "推送 processSheet.match 失败");
            }

            _logger.LogInformation(
                "【规则动作】DownloadProcessSheet 完成 RuleId={RuleId} Device={Device} Sheet={Sheet} Row={Row}",
                context.Rule.Id, deviceName, result.Match.SheetId, result.Match.RowId);
        }
    }
}
