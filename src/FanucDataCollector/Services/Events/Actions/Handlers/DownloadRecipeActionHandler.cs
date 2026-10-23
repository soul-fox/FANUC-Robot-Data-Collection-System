using FanucDataCollector.Data;
using FanucDataCollector.Options;
using FanucDataCollector.Services.Recipe;
using FanucDataCollector.Services.WorkOrder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    public class DownloadRecipeActionHandler : ITriggerActionHandler
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<DownloadRecipeActionHandler> _logger;

        public DownloadRecipeActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<DownloadRecipeActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "DownloadRecipe";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var modules = scope.ServiceProvider.GetRequiredService<IOptions<ModulesOptions>>().Value;
            if (!modules.Recipe)
            {
                _logger.LogInformation("【规则动作】Recipe 模块关闭，跳过 DownloadRecipe RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var download = scope.ServiceProvider.GetRequiredService<IRecipeDownloadService>();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var workOrders = scope.ServiceProvider.GetRequiredService<IWorkOrderManagementService>();

            long? productTypeId = action.ProductTypeId;
            Dictionary<string, string>? attrs = null;
            var workOrderId = ActionTemplateResolver.ResolveWorkOrderId(context, action);

            if (action.UseRuleProduct)
            {
                if (workOrderId.HasValue && workOrderId.Value > 0)
                {
                    var wo = await workOrders.GetByIdAsync(workOrderId.Value, ct);
                    if (wo != null)
                    {
                        productTypeId ??= wo.ProductTypeId;
                        attrs = await workOrders.GetAttributesAsync(wo.Id, ct);
                    }
                }
                else if (context.ProductId.HasValue)
                {
                    var product = await db.Products.AsNoTracking()
                        .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition)
                        .FirstOrDefaultAsync(p => p.Id == context.ProductId.Value, ct);
                    if (product != null)
                    {
                        productTypeId ??= product.ProductTypeId;
                        attrs = product.AttributeValues
                            .Where(v => v.AttributeDefinition != null)
                            .ToDictionary(v => v.AttributeDefinition!.AttributeKey, v => v.AttributeValue ?? "");
                    }
                }
            }

            if (!action.RecipeId.HasValue && (!productTypeId.HasValue || productTypeId.Value <= 0))
            {
                _logger.LogWarning(
                    "【规则动作】DownloadRecipe 缺少 recipeId/productTypeId，跳过 RuleId={RuleId}",
                    context.Rule.Id);
                return;
            }

            var deviceScope = ActionTemplateResolver.Resolve(action.DeviceScope, context, action);
            if (string.IsNullOrWhiteSpace(deviceScope))
                deviceScope = context.Vars.TryGetValue("deviceScope", out var ds) ? ds : null;

            var task = await download.DownloadAsync(new RecipeDownloadRequest
            {
                RecipeId = action.RecipeId,
                ProductTypeId = productTypeId,
                Attributes = attrs,
                WorkOrderId = workOrderId,
                DeviceScope = string.IsNullOrWhiteSpace(deviceScope) ? null : deviceScope,
                TriggerSource = $"trigger_rule:{context.Rule.Id}",
                FailureStrategy = string.IsNullOrWhiteSpace(action.FailureStrategy) ? "AlarmOnly" : action.FailureStrategy,
                Operator = action.Operator ?? "trigger_rule",
                Reason = $"Rule#{context.Rule.Id} {context.DeviceName}/{context.SignalName}"
            }, ct);

            _logger.LogInformation(
                "【规则动作】DownloadRecipe 完成 RuleId={RuleId} TaskId={TaskId} Status={Status}",
                context.Rule.Id, task.Id, task.Status);
        }
    }
}
