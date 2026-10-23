using FanucDataCollector.Data;
using FanucDataCollector.Hubs;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 把当前产品上下文推到子前端（topic=subFrontend.product），用于图纸自动切换等。
    /// 无需复杂参数：优先用规则上下文中的 ProductId / WorkOrderId。
    /// </summary>
    public class PublishSubFrontendContextActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHubContext<DataCollectionHub, IDataCollectionClient> _hub;
        private readonly ILogger<PublishSubFrontendContextActionHandler> _logger;

        public PublishSubFrontendContextActionHandler(
            IServiceScopeFactory scopeFactory,
            IHubContext<DataCollectionHub, IDataCollectionClient> hub,
            ILogger<PublishSubFrontendContextActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _hub = hub;
            _logger = logger;
        }

        public string Type => "PublishSubFrontendContext";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();

            long? productId = context.ProductId;
            long? productTypeId = null;
            string? productCode = null;
            string? productTypeName = null;
            Dictionary<string, string> attrs = new(StringComparer.OrdinalIgnoreCase);

            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action) ?? context.WorkOrderId;

            if ((!productId.HasValue || productId <= 0) && workOrderId.HasValue && workOrderId > 0)
            {
                var wo = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workOrderId.Value, ct);
                productTypeId = wo?.ProductTypeId;
                attrs = await workOrders.GetAttributesAsync(workOrderId.Value, ct);
            }

            if (productId.HasValue && productId > 0)
            {
                var product = await db.Products.AsNoTracking()
                    .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                    .Include(p => p.ProductType)
                    .FirstOrDefaultAsync(p => p.Id == productId.Value, ct);
                if (product != null)
                {
                    productCode = product.ProductCode;
                    productTypeId = product.ProductTypeId;
                    productTypeName = product.ProductType?.Name;
                    attrs = product.AttributeValues
                        .Where(v => v.AttributeDefinition != null)
                        .ToDictionary(v => v.AttributeDefinition!.AttributeKey, v => v.AttributeValue ?? "", StringComparer.OrdinalIgnoreCase);
                }
            }
            else if (productTypeId.HasValue && productTypeId > 0)
            {
                var pt = await db.ProductTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == productTypeId.Value, ct);
                productTypeName = pt?.Name;
            }

            if ((!productId.HasValue || productId <= 0) && (!productTypeId.HasValue || productTypeId <= 0) && attrs.Count == 0)
            {
                _logger.LogWarning(
                    "【规则动作】PublishSubFrontendContext 无产品上下文，跳过 RuleId={RuleId}",
                    context.Rule.Id);
                if (string.Equals(action.FailureStrategy, "Interlock", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("PublishSubFrontendContext：缺少产品上下文");
                return;
            }

            if (string.IsNullOrWhiteSpace(productTypeName) && productTypeId.HasValue)
            {
                var pt = await db.ProductTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == productTypeId.Value, ct);
                productTypeName = pt?.Name;
            }

            var payload = new
            {
                productId,
                productCode,
                productTypeId,
                productTypeName,
                attributes = attrs,
                workOrderId,
                deviceName = context.DeviceName,
                signalName = context.SignalName,
                consoleCode = ActionTemplateResolver.Resolve(action.Remark, context, action)
            };

            var evt = new RuleEventDto
            {
                Topic = "subFrontend.product",
                RuleId = context.Rule.Id,
                DeviceName = context.DeviceName,
                SignalName = context.SignalName,
                Payload = payload,
                Timestamp = DateTime.UtcNow
            };

            await _hub.Clients.All.ReceiveRuleEvent(evt);
            _logger.LogInformation(
                "【规则动作】PublishSubFrontendContext RuleId={RuleId} ProductType={TypeId} Product={ProductId}",
                context.Rule.Id, productTypeId, productId);
        }
    }
}
