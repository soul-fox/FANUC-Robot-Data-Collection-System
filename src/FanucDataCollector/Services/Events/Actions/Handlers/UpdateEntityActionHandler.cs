using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Globalization;

namespace FanucDataCollector.Services.Events.Actions.Handlers
{
    /// <summary>
    /// 白名单实体字段更新。MVP：WorkOrder / Product / ProductionCycleSession。
    /// </summary>
    public class UpdateEntityActionHandler : ITriggerActionHandler
    {
        private static readonly HashSet<string> WorkOrderFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "status", "completedQty", "plannedQty", "actualStartAt", "actualEndAt",
            "stationId", "productionLineId", "productTypeId"
        };

        private static readonly HashSet<string> ProductFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "status"
        };

        private static readonly HashSet<string> SessionFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "status", "description", "productId"
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<UpdateEntityActionHandler> _logger;

        public UpdateEntityActionHandler(
            IServiceScopeFactory scopeFactory,
            ILogger<UpdateEntityActionHandler> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public string Type => "UpdateEntity";

        public async Task ExecuteAsync(TriggerActionContext context, TriggerRuleAction action, CancellationToken ct = default)
        {
            var entity = (action.Entity ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(entity) || action.Set == null || action.Set.Count == 0)
            {
                _logger.LogWarning("【规则动作】UpdateEntity 缺少 entity/set RuleId={RuleId}", context.Rule.Id);
                return;
            }

            var id = ActionTemplateResolver.ResolveLong(action.Id, context, action);
            if ((!id.HasValue || id.Value <= 0) &&
                string.Equals(entity, "WorkOrder", StringComparison.OrdinalIgnoreCase))
            {
                id = context.WorkOrderId;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            if (string.Equals(entity, "WorkOrder", StringComparison.OrdinalIgnoreCase))
            {
                var modules = scope.ServiceProvider.GetRequiredService<IOptions<ModulesOptions>>().Value;
                if (!modules.WorkOrder)
                {
                    _logger.LogInformation("【规则动作】WorkOrder 模块关闭，跳过 UpdateEntity RuleId={RuleId}", context.Rule.Id);
                    return;
                }

                if (!id.HasValue || id.Value <= 0)
                {
                    _logger.LogWarning("【规则动作】UpdateEntity WorkOrder 缺少 id RuleId={RuleId}", context.Rule.Id);
                    return;
                }

                var wo = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id.Value, ct);
                if (wo == null)
                {
                    _logger.LogWarning("【规则动作】WorkOrder#{Id} 不存在", id);
                    return;
                }

                ApplyWorkOrder(wo, action.Set, context, action);
                wo.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                context.WorkOrderId = wo.Id;
                context.Vars["workOrderId"] = wo.Id.ToString(CultureInfo.InvariantCulture);
                context.Vars["workOrderStatus"] = wo.Status;
                _logger.LogInformation("【规则动作】UpdateEntity WorkOrder#{Id} 完成", wo.Id);
                return;
            }

            if (string.Equals(entity, "Product", StringComparison.OrdinalIgnoreCase))
            {
                if (!id.HasValue || id.Value <= 0)
                    id = context.ProductId;
                if (!id.HasValue || id.Value <= 0)
                {
                    _logger.LogWarning("【规则动作】UpdateEntity Product 缺少 id RuleId={RuleId}", context.Rule.Id);
                    return;
                }

                var product = await db.Products.FirstOrDefaultAsync(x => x.Id == id.Value, ct);
                if (product == null)
                {
                    _logger.LogWarning("【规则动作】Product#{Id} 不存在", id);
                    return;
                }

                foreach (var (key, raw) in action.Set)
                {
                    if (!ProductFields.Contains(key)) continue;
                    var val = ActionTemplateResolver.Resolve(raw, context, action);
                    if (string.Equals(key, "status", StringComparison.OrdinalIgnoreCase))
                        product.Status = val;
                }

                await db.SaveChangesAsync(ct);
                _logger.LogInformation("【规则动作】UpdateEntity Product#{Id} 完成", product.Id);
                return;
            }

            if (string.Equals(entity, "ProductionCycleSession", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entity, "Session", StringComparison.OrdinalIgnoreCase))
            {
                ProductionCycleSessionEntity? session = null;
                if (id.HasValue && id.Value > 0)
                {
                    session = await db.ProductionCycleSessions.FirstOrDefaultAsync(x => x.Id == id.Value, ct);
                }
                else if (!string.IsNullOrWhiteSpace(context.SessionId))
                {
                    session = await db.ProductionCycleSessions
                        .FirstOrDefaultAsync(x => x.SessionId == context.SessionId, ct);
                }

                if (session == null)
                {
                    _logger.LogWarning("【规则动作】UpdateEntity Session 未找到 RuleId={RuleId}", context.Rule.Id);
                    return;
                }

                foreach (var (key, raw) in action.Set)
                {
                    if (!SessionFields.Contains(key)) continue;
                    var val = ActionTemplateResolver.Resolve(raw, context, action);
                    if (string.Equals(key, "status", StringComparison.OrdinalIgnoreCase))
                        session.Status = val;
                    else if (string.Equals(key, "description", StringComparison.OrdinalIgnoreCase))
                        session.Description = val;
                    else if (string.Equals(key, "productId", StringComparison.OrdinalIgnoreCase)
                             && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
                        session.ProductId = pid;
                }

                await db.SaveChangesAsync(ct);
                _logger.LogInformation("【规则动作】UpdateEntity Session#{Id} 完成", session.Id);
                return;
            }

            _logger.LogWarning("【规则动作】UpdateEntity 不支持实体 {Entity}", entity);
        }

        private static void ApplyWorkOrder(
            Data.Entities.WorkOrder wo,
            Dictionary<string, string> set,
            TriggerActionContext context,
            TriggerRuleAction action)
        {
            foreach (var (key, raw) in set)
            {
                if (!WorkOrderFields.Contains(key)) continue;
                var val = ActionTemplateResolver.Resolve(raw, context, action);

                if (string.Equals(key, "status", StringComparison.OrdinalIgnoreCase))
                    wo.Status = val;
                else if (string.Equals(key, "completedQty", StringComparison.OrdinalIgnoreCase)
                         && decimal.TryParse(val, NumberStyles.Number, CultureInfo.InvariantCulture, out var cq))
                    wo.CompletedQty = cq;
                else if (string.Equals(key, "plannedQty", StringComparison.OrdinalIgnoreCase)
                         && decimal.TryParse(val, NumberStyles.Number, CultureInfo.InvariantCulture, out var pq))
                    wo.PlannedQty = pq;
                else if (string.Equals(key, "actualStartAt", StringComparison.OrdinalIgnoreCase))
                    wo.ActualStartAt = ParseDate(val) ?? wo.ActualStartAt;
                else if (string.Equals(key, "actualEndAt", StringComparison.OrdinalIgnoreCase))
                    wo.ActualEndAt = ParseDate(val) ?? wo.ActualEndAt;
                else if (string.Equals(key, "stationId", StringComparison.OrdinalIgnoreCase)
                         && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid))
                    wo.StationId = sid;
                else if (string.Equals(key, "productionLineId", StringComparison.OrdinalIgnoreCase)
                         && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid))
                    wo.ProductionLineId = lid;
                else if (string.Equals(key, "productTypeId", StringComparison.OrdinalIgnoreCase)
                         && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ptid))
                    wo.ProductTypeId = ptid;
            }
        }

        private static DateTime? ParseDate(string? val)
        {
            if (string.IsNullOrWhiteSpace(val)) return null;
            if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime();
            return null;
        }
    }
}
