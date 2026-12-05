using System.Text.Json;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Events.Attributes;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Events.ActionFlows
{
    public interface IActionFlowService
    {
        Task<List<ActionFlowListItem>> ListAsync(bool? enable, CancellationToken ct = default);
        Task<ActionFlow?> GetAsync(long id, CancellationToken ct = default);
        Task<ActionFlow> CreateAsync(ActionFlowUpsertRequest req, CancellationToken ct = default);
        Task<ActionFlow?> UpdateAsync(long id, ActionFlowUpsertRequest req, CancellationToken ct = default);
        Task<bool> DeleteAsync(long id, CancellationToken ct = default);
        Task<ActionFlow?> ImportFromActionsAsync(long id, List<TriggerRuleAction> actions, CancellationToken ct = default);
        /// <summary>动作库中已声明的查表暂存名（配置下拉）+ 设备级运行时暂存。</summary>
        Task<List<StagedFilterCatalogItem>> ListStagedFilterCatalogAsync(
            string? deviceName = null,
            CancellationToken ct = default);
    }

    public class StagedFilterCatalogItem
    {
        public string Name { get; set; } = string.Empty;
        public string? Purpose { get; set; }
        public long? SheetId { get; set; }
        public long? LibraryId { get; set; }
        public string? AttributeKey { get; set; }
        public string? FromColumn { get; set; }
        /// <summary>声明来源：动作流名 / runtime</summary>
        public string? Source { get; set; }
        public long? FlowId { get; set; }
        /// <summary>是否已有运行时值（设备级缓存）</summary>
        public bool HasRuntimeValue { get; set; }
        public string? RuntimeValue { get; set; }
    }

    public class ActionFlowListItem
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public string? Description { get; set; }
        public string? Tags { get; set; }
        public int NodeCount { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class ActionFlowUpsertRequest
    {
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
        public string? Tags { get; set; }
        public ActionFlowGraph? Graph { get; set; }
        public string? GraphJson { get; set; }
    }

    public class ActionFlowService : IActionFlowService
    {
        private static readonly JsonSerializerOptions JsonWrite = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private readonly DeviceCollectionDbContext _db;
        private readonly IActionFlowExecutor _executor;
        private readonly IStagedFilterStore _stagedFilterStore;
        private readonly ILogger<ActionFlowService> _logger;

        public ActionFlowService(
            DeviceCollectionDbContext db,
            IActionFlowExecutor executor,
            IStagedFilterStore stagedFilterStore,
            ILogger<ActionFlowService> logger)
        {
            _db = db;
            _executor = executor;
            _stagedFilterStore = stagedFilterStore;
            _logger = logger;
        }

        public async Task<List<ActionFlowListItem>> ListAsync(bool? enable, CancellationToken ct = default)
        {
            var q = _db.ActionFlows.AsNoTracking().AsQueryable();
            if (enable.HasValue)
                q = q.Where(x => x.Enable == enable.Value);

            var rows = await q.OrderBy(x => x.Name).ToListAsync(ct);
            return rows.Select(f =>
            {
                var graph = ActionFlowExecutor.ParseGraph(f.GraphJson);
                return new ActionFlowListItem
                {
                    Id = f.Id,
                    Name = f.Name,
                    Enable = f.Enable,
                    Description = f.Description,
                    Tags = f.Tags,
                    NodeCount = graph?.Nodes?.Count ?? 0,
                    UpdatedAt = f.UpdatedAt
                };
            }).ToList();
        }

        public Task<ActionFlow?> GetAsync(long id, CancellationToken ct = default)
            => _db.ActionFlows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

        public async Task<ActionFlow> CreateAsync(ActionFlowUpsertRequest req, CancellationToken ct = default)
        {
            var name = (req.Name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("名称不能为空");

            if (await _db.ActionFlows.AnyAsync(x => x.Name == name, ct))
                throw new InvalidOperationException($"动作流名称「{name}」已存在");

            var entity = new ActionFlow
            {
                Name = name,
                Enable = req.Enable,
                Description = req.Description,
                Tags = req.Tags,
                GraphJson = ResolveGraphJson(req),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            if (string.IsNullOrWhiteSpace(entity.GraphJson))
            {
                var empty = _executor.BuildLinearGraph(Array.Empty<TriggerRuleAction>());
                entity.GraphJson = JsonSerializer.Serialize(empty, JsonWrite);
            }

            _db.ActionFlows.Add(entity);
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("创建动作流 Id={Id} Name={Name}", entity.Id, entity.Name);
            return entity;
        }

        public async Task<ActionFlow?> UpdateAsync(long id, ActionFlowUpsertRequest req, CancellationToken ct = default)
        {
            var entity = await _db.ActionFlows.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity == null) return null;

            var name = (req.Name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("名称不能为空");

            if (await _db.ActionFlows.AnyAsync(x => x.Name == name && x.Id != id, ct))
                throw new InvalidOperationException($"动作流名称「{name}」已存在");

            entity.Name = name;
            entity.Enable = req.Enable;
            entity.Description = req.Description;
            entity.Tags = req.Tags;
            var graphJson = ResolveGraphJson(req);
            if (graphJson != null)
                entity.GraphJson = graphJson;
            entity.UpdatedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<bool> DeleteAsync(long id, CancellationToken ct = default)
        {
            var entity = await _db.ActionFlows.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity == null) return false;

            var bound = await _db.TriggerRules.CountAsync(r => r.ActionFlowId == id, ct);
            if (bound > 0)
                throw new InvalidOperationException($"仍有 {bound} 条触发规则绑定此动作流，请先解绑");

            _db.ActionFlows.Remove(entity);
            await _db.SaveChangesAsync(ct);
            return true;
        }

        public async Task<ActionFlow?> ImportFromActionsAsync(
            long id,
            List<TriggerRuleAction> actions,
            CancellationToken ct = default)
        {
            var entity = await _db.ActionFlows.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (entity == null) return null;

            var graph = _executor.BuildLinearGraph(actions ?? new List<TriggerRuleAction>());
            entity.GraphJson = JsonSerializer.Serialize(graph, JsonWrite);
            entity.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<List<StagedFilterCatalogItem>> ListStagedFilterCatalogAsync(
            string? deviceName = null,
            CancellationToken ct = default)
        {
            var map = new Dictionary<string, StagedFilterCatalogItem>(StringComparer.OrdinalIgnoreCase);
            var flows = await _db.ActionFlows.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
            foreach (var f in flows)
            {
                var graph = ActionFlowExecutor.ParseGraph(f.GraphJson);
                if (graph?.Nodes == null) continue;
                foreach (var node in graph.Nodes)
                {
                    var action = node.Data?.Action;
                    if (action == null) continue;
                    if (!string.Equals(action.Type, "LookupEnrich", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var bindings = action.OutputBindings
                                   ?? Attributes.AttributeMappingEngine.ReadOutputBindings(action);
                    foreach (var b in bindings)
                    {
                        var name = (b.StageName ?? b.TargetKey ?? b.FromColumn ?? "").Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        if (!map.TryGetValue(name, out var item))
                        {
                            item = new StagedFilterCatalogItem { Name = name };
                            map[name] = item;
                        }
                        item.Purpose = b.Purpose;
                        item.SheetId = b.SheetId;
                        item.LibraryId = b.LibraryId;
                        item.AttributeKey = b.TargetKey ?? b.BindKey;
                        item.FromColumn = b.FromColumn;
                        item.Source = f.Name;
                        item.FlowId = f.Id;
                    }
                }
            }

            foreach (var live in _stagedFilterStore.List(deviceName))
            {
                if (string.IsNullOrWhiteSpace(live.Name)) continue;
                if (!map.TryGetValue(live.Name, out var item))
                {
                    item = new StagedFilterCatalogItem
                    {
                        Name = live.Name.Trim(),
                        Source = "runtime"
                    };
                    map[item.Name] = item;
                }
                item.HasRuntimeValue = true;
                item.RuntimeValue = live.Value;
                if (string.IsNullOrWhiteSpace(item.Purpose)) item.Purpose = live.Purpose;
                if (item.SheetId is null or <= 0) item.SheetId = live.SheetId;
                if (item.LibraryId is null or <= 0) item.LibraryId = live.LibraryId;
                if (string.IsNullOrWhiteSpace(item.AttributeKey)) item.AttributeKey = live.AttributeKey;
                if (string.IsNullOrWhiteSpace(item.FromColumn)) item.FromColumn = live.FromColumn;
            }

            return map.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string? ResolveGraphJson(ActionFlowUpsertRequest req)
        {
            if (req.Graph != null)
                return JsonSerializer.Serialize(req.Graph, JsonWrite);
            if (req.GraphJson != null)
                return string.IsNullOrWhiteSpace(req.GraphJson) ? null : req.GraphJson;
            return null;
        }
    }
}
