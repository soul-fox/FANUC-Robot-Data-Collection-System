using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace FanucDataCollector.Services.WorkOrder
{
    public class WorkOrderPlanService : IWorkOrderPlanService
    {
        private static readonly string[] QueueStatuses =
        {
            WorkOrderStatus.Released,
            WorkOrderStatus.Active,
            WorkOrderStatus.Paused
        };

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<WorkOrderPlanService> _logger;

        public WorkOrderPlanService(IServiceScopeFactory scopeFactory, ILogger<WorkOrderPlanService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<List<WorkOrderPlanProfile>> ListProfilesAsync(
            long? lineId, long? stationId, string? kind, bool? enable, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var q = db.WorkOrderPlanProfiles.AsNoTracking()
                .Include(p => p.Filters)
                .Include(p => p.SortKeys)
                .AsQueryable();
            if (lineId.HasValue) q = q.Where(p => p.ProductionLineId == null || p.ProductionLineId == lineId);
            if (stationId.HasValue) q = q.Where(p => p.StationId == null || p.StationId == stationId);
            if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(p => p.ProfileKind == kind.Trim());
            if (enable.HasValue) q = q.Where(p => p.Enable == enable.Value);
            var list = await q.OrderByDescending(p => p.Priority).ThenBy(p => p.Id).ToListAsync(ct);
            foreach (var p in list)
            {
                p.Filters = p.Filters.OrderBy(f => f.DisplayOrder).ThenBy(f => f.Id).ToList();
                p.SortKeys = p.SortKeys.OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
            }
            return list;
        }

        public async Task<WorkOrderPlanProfile?> GetProfileAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var p = await db.WorkOrderPlanProfiles.AsNoTracking()
                .Include(x => x.Filters)
                .Include(x => x.SortKeys)
                .FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p == null) return null;
            p.Filters = p.Filters.OrderBy(f => f.DisplayOrder).ThenBy(f => f.Id).ToList();
            p.SortKeys = p.SortKeys.OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
            return p;
        }

        public async Task<WorkOrderPlanProfile> CreateProfileAsync(UpsertPlanProfileRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            ValidateProfileRequest(req);
            var entity = new WorkOrderPlanProfile
            {
                Name = req.Name.Trim(),
                ProfileKind = NormalizeKind(req.ProfileKind),
                ParentProfileId = req.ParentProfileId,
                ProductionLineId = req.ProductionLineId,
                StationId = req.StationId,
                Priority = req.Priority,
                Enable = req.Enable,
                Description = req.Description,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.WorkOrderPlanProfiles.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<WorkOrderPlanProfile> UpdateProfileAsync(long id, UpsertPlanProfileRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            ValidateProfileRequest(req);
            var entity = await db.WorkOrderPlanProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("计划规则不存在");
            entity.Name = req.Name.Trim();
            entity.ProfileKind = NormalizeKind(req.ProfileKind);
            entity.ParentProfileId = req.ParentProfileId;
            entity.ProductionLineId = req.ProductionLineId;
            entity.StationId = req.StationId;
            entity.Priority = req.Priority;
            entity.Enable = req.Enable;
            entity.Description = req.Description;
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteProfileAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkOrderPlanProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("计划规则不存在");
            db.WorkOrderPlanProfiles.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<WorkOrderPlanFilter> UpsertFilterAsync(
            long profileId, long? filterId, UpsertPlanFilterRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            if (!await db.WorkOrderPlanProfiles.AnyAsync(p => p.Id == profileId, ct))
                throw new ArgumentException("计划规则不存在");
            if (string.IsNullOrWhiteSpace(req.FieldKey))
                throw new ArgumentException("筛选字段不能为空");

            WorkOrderPlanFilter entity;
            if (filterId.HasValue)
            {
                entity = await db.WorkOrderPlanFilters.FirstOrDefaultAsync(f => f.Id == filterId && f.ProfileId == profileId, ct)
                    ?? throw new ArgumentException("筛选条件不存在");
            }
            else
            {
                entity = new WorkOrderPlanFilter { ProfileId = profileId, CreatedAt = DateTime.UtcNow };
                db.WorkOrderPlanFilters.Add(entity);
            }

            entity.FieldKey = req.FieldKey.Trim();
            entity.Operator = string.IsNullOrWhiteSpace(req.Operator) ? "eq" : req.Operator.Trim().ToLowerInvariant();
            entity.ValueText = req.ValueText ?? string.Empty;
            entity.DisplayOrder = req.DisplayOrder;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteFilterAsync(long filterId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkOrderPlanFilters.FirstOrDefaultAsync(f => f.Id == filterId, ct)
                ?? throw new ArgumentException("筛选条件不存在");
            db.WorkOrderPlanFilters.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<WorkOrderPlanSortKey> UpsertSortKeyAsync(
            long profileId, long? sortKeyId, UpsertPlanSortKeyRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            if (!await db.WorkOrderPlanProfiles.AnyAsync(p => p.Id == profileId, ct))
                throw new ArgumentException("计划规则不存在");
            if (string.IsNullOrWhiteSpace(req.FieldKey))
                throw new ArgumentException("排序字段不能为空");

            WorkOrderPlanSortKey entity;
            if (sortKeyId.HasValue)
            {
                entity = await db.WorkOrderPlanSortKeys.FirstOrDefaultAsync(s => s.Id == sortKeyId && s.ProfileId == profileId, ct)
                    ?? throw new ArgumentException("排序键不存在");
            }
            else
            {
                entity = new WorkOrderPlanSortKey { ProfileId = profileId, CreatedAt = DateTime.UtcNow };
                db.WorkOrderPlanSortKeys.Add(entity);
            }

            entity.FieldKey = req.FieldKey.Trim();
            entity.Direction = string.Equals(req.Direction, "desc", StringComparison.OrdinalIgnoreCase) ? "desc" : "asc";
            entity.DisplayOrder = req.DisplayOrder;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteSortKeyAsync(long sortKeyId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.WorkOrderPlanSortKeys.FirstOrDefaultAsync(s => s.Id == sortKeyId, ct)
                ?? throw new ArgumentException("排序键不存在");
            db.WorkOrderPlanSortKeys.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<WorkOrderPlanProfile?> ResolveProfileAsync(long? lineId, long? stationId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await ResolveProfileInternalAsync(db, lineId, stationId, ct);
        }

        public async Task RecalculateForWorkOrderAsync(long workOrderId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var wo = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workOrderId, ct);
            if (wo == null) return;
            await RecalculateGroupAsync(db, wo.ProductionLineId, wo.StationId, ct);
        }

        public async Task<PlanRecalculateResult> RecalculateAsync(long? lineId, long? stationId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            if (stationId.HasValue)
            {
                long? resolvedLine = lineId;
                if (!resolvedLine.HasValue)
                {
                    var st = await db.Stations.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stationId, ct);
                    resolvedLine = st?.ProductionLineId;
                }
                return await RecalculateGroupAsync(db, resolvedLine, stationId, ct);
            }

            // 按产线内各工位 + 无工位分组分别重算
            var q = db.WorkOrders.AsNoTracking()
                .Where(w => QueueStatuses.Contains(w.Status));
            if (lineId.HasValue) q = q.Where(w => w.ProductionLineId == lineId);
            var groups = await q
                .Select(w => new { w.ProductionLineId, w.StationId })
                .Distinct()
                .ToListAsync(ct);

            if (groups.Count == 0)
            {
                // 即使没有工单，也尝试重算指定产线的空队列
                return await RecalculateGroupAsync(db, lineId, null, ct);
            }

            var total = new PlanRecalculateResult();
            foreach (var g in groups)
            {
                var r = await RecalculateGroupAsync(db, g.ProductionLineId, g.StationId, ct);
                total.Scanned += r.Scanned;
                total.Eligible += r.Eligible;
                total.Filtered += r.Filtered;
            }
            total.Message = $"已重算 {groups.Count} 个分组：扫描 {total.Scanned}，入队 {total.Eligible}，筛除 {total.Filtered}";
            return total;
        }

        private async Task<PlanRecalculateResult> RecalculateGroupAsync(
            DeviceCollectionDbContext db, long? lineId, long? stationId, CancellationToken ct)
        {
            var profile = await ResolveProfileInternalAsync(db, lineId, stationId, ct);
            var filters = new List<WorkOrderPlanFilter>();
            var sortKeys = new List<WorkOrderPlanSortKey>();

            if (profile != null)
            {
                // Specific 可继承父级筛选/排序：自身优先，父级补齐（同 field 不重复）
                var ownFilters = await db.WorkOrderPlanFilters.AsNoTracking()
                    .Where(f => f.ProfileId == profile.Id)
                    .OrderBy(f => f.DisplayOrder).ThenBy(f => f.Id)
                    .ToListAsync(ct);
                var ownSorts = await db.WorkOrderPlanSortKeys.AsNoTracking()
                    .Where(s => s.ProfileId == profile.Id)
                    .OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id)
                    .ToListAsync(ct);

                filters.AddRange(ownFilters);
                sortKeys.AddRange(ownSorts);

                if (profile.ParentProfileId.HasValue)
                {
                    var parentFilters = await db.WorkOrderPlanFilters.AsNoTracking()
                        .Where(f => f.ProfileId == profile.ParentProfileId)
                        .OrderBy(f => f.DisplayOrder).ThenBy(f => f.Id)
                        .ToListAsync(ct);
                    var parentSorts = await db.WorkOrderPlanSortKeys.AsNoTracking()
                        .Where(s => s.ProfileId == profile.ParentProfileId)
                        .OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id)
                        .ToListAsync(ct);

                    foreach (var f in parentFilters)
                    {
                        if (filters.All(x => !string.Equals(x.FieldKey, f.FieldKey, StringComparison.OrdinalIgnoreCase)))
                            filters.Add(f);
                    }
                    if (sortKeys.Count == 0)
                        sortKeys.AddRange(parentSorts);
                }
            }

            var q = db.WorkOrders
                .Include(w => w.AttributeValues)
                .ThenInclude(v => v.AttributeDefinition)
                .Where(w => QueueStatuses.Contains(w.Status));

            if (lineId.HasValue)
                q = q.Where(w => w.ProductionLineId == lineId);
            if (stationId.HasValue)
                q = q.Where(w => w.StationId == stationId);
            else
                q = q.Where(w => w.StationId == null);

            var orders = await q.ToListAsync(ct);
            var attrsByWo = orders.ToDictionary(
                w => w.Id,
                w => w.AttributeValues
                    .Where(v => v.AttributeDefinition != null)
                    .ToDictionary(v => v.AttributeDefinition!.AttributeKey, v => v.AttributeValue ?? string.Empty,
                        StringComparer.OrdinalIgnoreCase));

            var eligible = new List<Data.Entities.WorkOrder>();
            var filtered = 0;

            foreach (var wo in orders)
            {
                attrsByWo.TryGetValue(wo.Id, out var attrs);
                attrs ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (profile == null || filters.Count == 0)
                {
                    // 无规则或无筛选：全部入队
                    wo.QueueEligible = true;
                    wo.QueueFilterReason = null;
                    wo.PlanProfileId = profile?.Id;
                    eligible.Add(wo);
                    continue;
                }

                var (ok, reason) = EvaluateFilters(wo, attrs, filters);
                wo.QueueEligible = ok;
                wo.QueueFilterReason = ok ? null : reason;
                wo.PlanProfileId = profile.Id;
                if (ok) eligible.Add(wo);
                else
                {
                    wo.SortOrder = null;
                    filtered++;
                }
            }

            // 排序
            if (sortKeys.Count > 0)
            {
                eligible = eligible
                    .OrderBy(w => 0)
                    .ThenBy(w => w, new WorkOrderPlanComparer(sortKeys, attrsByWo))
                    .ThenBy(w => w.Id)
                    .ToList();
            }
            else
            {
                eligible = eligible
                    .OrderBy(w => w.PlannedStart ?? DateTime.MaxValue)
                    .ThenBy(w => w.Id)
                    .ToList();
            }

            for (var i = 0; i < eligible.Count; i++)
            {
                eligible[i].SortOrder = i + 1;
                eligible[i].UpdatedAt = DateTime.UtcNow;
            }

            foreach (var wo in orders.Where(w => !w.QueueEligible))
                wo.UpdatedAt = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);

            var result = new PlanRecalculateResult
            {
                ProfileId = profile?.Id,
                ProfileName = profile?.Name,
                Scanned = orders.Count,
                Eligible = eligible.Count,
                Filtered = filtered,
                Message = profile == null
                    ? $"无匹配计划规则，已按默认(计划开始)排序：入队 {eligible.Count}"
                    : $"规则 [{profile.Name}]：扫描 {orders.Count}，入队 {eligible.Count}，筛除 {filtered}"
            };

            _logger.LogInformation(
                "【工单计划】重算 Line={Line} Station={Station} Profile={Profile} Scanned={Scanned} Eligible={Eligible} Filtered={Filtered}",
                lineId, stationId, profile?.Id, result.Scanned, result.Eligible, result.Filtered);

            return result;
        }

        private static async Task<WorkOrderPlanProfile?> ResolveProfileInternalAsync(
            DeviceCollectionDbContext db, long? lineId, long? stationId, CancellationToken ct)
        {
            var all = await db.WorkOrderPlanProfiles.AsNoTracking()
                .Where(p => p.Enable)
                .ToListAsync(ct);

            if (stationId.HasValue)
            {
                var specific = all
                    .Where(p => IsSpecific(p.ProfileKind) && p.StationId == stationId)
                    .OrderByDescending(p => p.Priority)
                    .ThenByDescending(p => p.Id)
                    .FirstOrDefault();
                if (specific != null) return specific;
            }

            // 产线级通用
            if (lineId.HasValue)
            {
                var lineTemplate = all
                    .Where(p => IsTemplate(p.ProfileKind) && p.ProductionLineId == lineId && p.StationId == null)
                    .OrderByDescending(p => p.Priority)
                    .ThenByDescending(p => p.Id)
                    .FirstOrDefault();
                if (lineTemplate != null) return lineTemplate;
            }

            // 全局通用
            return all
                .Where(p => IsTemplate(p.ProfileKind) && p.ProductionLineId == null && p.StationId == null)
                .OrderByDescending(p => p.Priority)
                .ThenByDescending(p => p.Id)
                .FirstOrDefault();
        }

        private static (bool ok, string? reason) EvaluateFilters(
            Data.Entities.WorkOrder wo,
            IReadOnlyDictionary<string, string> attrs,
            IReadOnlyList<WorkOrderPlanFilter> filters)
        {
            foreach (var f in filters.OrderBy(x => x.DisplayOrder).ThenBy(x => x.Id))
            {
                var raw = GetFieldRaw(wo, attrs, f.FieldKey);
                if (!MatchOperator(raw, f.Operator, f.ValueText))
                {
                    return (false, $"不满足筛选: {f.FieldKey} {f.Operator} {f.ValueText}");
                }
            }
            return (true, null);
        }

        private static string? GetFieldRaw(
            Data.Entities.WorkOrder wo,
            IReadOnlyDictionary<string, string> attrs,
            string fieldKey)
        {
            if (string.IsNullOrWhiteSpace(fieldKey)) return null;
            var key = fieldKey.Trim();
            if (key.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
            {
                var attrKey = key[5..];
                return attrs.TryGetValue(attrKey, out var v) ? v : null;
            }

            return key.ToLowerInvariant() switch
            {
                "orderno" => wo.OrderNo,
                "status" => wo.Status,
                "plannedqty" => wo.PlannedQty.ToString(CultureInfo.InvariantCulture),
                "completedqty" => wo.CompletedQty.ToString(CultureInfo.InvariantCulture),
                "producttypeid" => wo.ProductTypeId?.ToString(CultureInfo.InvariantCulture),
                "productionlineid" => wo.ProductionLineId?.ToString(CultureInfo.InvariantCulture),
                "stationid" => wo.StationId?.ToString(CultureInfo.InvariantCulture),
                "plannedstart" => wo.PlannedStart?.ToString("O", CultureInfo.InvariantCulture),
                "plannedend" => wo.PlannedEnd?.ToString("O", CultureInfo.InvariantCulture),
                "createdat" => wo.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
                "sourcesystem" => wo.SourceSystem,
                _ => attrs.TryGetValue(key, out var v) ? v : null
            };
        }

        private static bool MatchOperator(string? raw, string op, string expected)
        {
            op = (op ?? "eq").Trim().ToLowerInvariant();
            expected ??= string.Empty;

            switch (op)
            {
                case "notempty":
                case "exists":
                    return !string.IsNullOrWhiteSpace(raw);
                case "empty":
                    return string.IsNullOrWhiteSpace(raw);
                case "in":
                {
                    var set = expected.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return set.Any(x => string.Equals(x, raw, StringComparison.OrdinalIgnoreCase));
                }
                case "ne":
                    return !string.Equals(raw ?? string.Empty, expected, StringComparison.OrdinalIgnoreCase);
                case "eq":
                    return string.Equals(raw ?? string.Empty, expected, StringComparison.OrdinalIgnoreCase);
                case "gt":
                case "gte":
                case "lt":
                case "lte":
                    return CompareOrdered(raw, expected, op);
                default:
                    return string.Equals(raw ?? string.Empty, expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool CompareOrdered(string? raw, string expected, string op)
        {
            if (TryParseDecimal(raw, out var rn) && TryParseDecimal(expected, out var en))
            {
                return op switch
                {
                    "gt" => rn > en,
                    "gte" => rn >= en,
                    "lt" => rn < en,
                    "lte" => rn <= en,
                    _ => false
                };
            }

            if (TryParseDate(raw, out var rd) && TryParseDate(expected, out var ed))
            {
                return op switch
                {
                    "gt" => rd > ed,
                    "gte" => rd >= ed,
                    "lt" => rd < ed,
                    "lte" => rd <= ed,
                    _ => false
                };
            }

            var cmp = string.Compare(raw ?? string.Empty, expected, StringComparison.OrdinalIgnoreCase);
            return op switch
            {
                "gt" => cmp > 0,
                "gte" => cmp >= 0,
                "lt" => cmp < 0,
                "lte" => cmp <= 0,
                _ => false
            };
        }

        private static bool TryParseDecimal(string? s, out decimal v) =>
            decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v);

        private static bool TryParseDate(string? s, out DateTime v) =>
            DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out v)
            || DateTime.TryParse(s, out v);

        private static void ValidateProfileRequest(UpsertPlanProfileRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                throw new ArgumentException("规则名称不能为空");
            var kind = NormalizeKind(req.ProfileKind);
            if (IsSpecific(kind) && (!req.StationId.HasValue || req.StationId <= 0))
                throw new ArgumentException("工位特定规则必须指定 stationId");
            if (IsTemplate(kind) && req.StationId.HasValue)
                throw new ArgumentException("通用规则不能绑定工位，请改用特定规则");
        }

        private static string NormalizeKind(string? kind)
        {
            if (string.Equals(kind, "Specific", StringComparison.OrdinalIgnoreCase)) return "Specific";
            return "Template";
        }

        private static bool IsSpecific(string? kind) =>
            string.Equals(kind, "Specific", StringComparison.OrdinalIgnoreCase);

        private static bool IsTemplate(string? kind) => !IsSpecific(kind);

        private sealed class WorkOrderPlanComparer : IComparer<Data.Entities.WorkOrder>
        {
            private readonly IReadOnlyList<WorkOrderPlanSortKey> _keys;
            private readonly IReadOnlyDictionary<long, Dictionary<string, string>> _attrs;

            public WorkOrderPlanComparer(
                IReadOnlyList<WorkOrderPlanSortKey> keys,
                IReadOnlyDictionary<long, Dictionary<string, string>> attrs)
            {
                _keys = keys;
                _attrs = attrs;
            }

            public int Compare(Data.Entities.WorkOrder? x, Data.Entities.WorkOrder? y)
            {
                if (ReferenceEquals(x, y)) return 0;
                if (x is null) return 1;
                if (y is null) return -1;

                _attrs.TryGetValue(x.Id, out var ax);
                _attrs.TryGetValue(y.Id, out var ay);
                ax ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ay ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var key in _keys)
                {
                    var xv = GetFieldRaw(x, ax, key.FieldKey);
                    var yv = GetFieldRaw(y, ay, key.FieldKey);
                    var cmp = CompareValues(xv, yv);
                    if (cmp == 0) continue;
                    return string.Equals(key.Direction, "desc", StringComparison.OrdinalIgnoreCase) ? -cmp : cmp;
                }
                return 0;
            }

            private static int CompareValues(string? a, string? b)
            {
                if (string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b)) return 0;
                if (string.IsNullOrWhiteSpace(a)) return 1; // nulls last
                if (string.IsNullOrWhiteSpace(b)) return -1;

                if (TryParseDecimal(a, out var an) && TryParseDecimal(b, out var bn))
                    return an.CompareTo(bn);
                if (TryParseDate(a, out var ad) && TryParseDate(b, out var bd))
                    return ad.CompareTo(bd);
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
