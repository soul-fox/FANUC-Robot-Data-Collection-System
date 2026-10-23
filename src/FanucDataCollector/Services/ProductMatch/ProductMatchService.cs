using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using ProductEntity = FanucDataCollector.Data.Entities.Product;

namespace FanucDataCollector.Services.ProductMatch
{
    public class ProductMatchService : IProductMatchService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ProductMatchService> _logger;

        public ProductMatchService(IServiceScopeFactory scopeFactory, ILogger<ProductMatchService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<List<ProductMatchProfile>> ListProfilesAsync(bool? enable, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var q = db.ProductMatchProfiles.AsNoTracking().Include(p => p.Rules).AsQueryable();
            if (enable.HasValue) q = q.Where(p => p.Enable == enable.Value);
            var list = await q.OrderByDescending(p => p.Id).ToListAsync(ct);
            foreach (var p in list)
                p.Rules = p.Rules.OrderByDescending(r => r.Priority).ThenBy(r => r.Id).ToList();
            return list;
        }

        public async Task<ProductMatchProfile?> GetProfileAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var p = await db.ProductMatchProfiles.AsNoTracking()
                .Include(x => x.Rules)
                .FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p != null)
                p.Rules = p.Rules.OrderByDescending(r => r.Priority).ThenBy(r => r.Id).ToList();
            return p;
        }

        public async Task<ProductMatchProfile> CreateProfileAsync(UpsertProductMatchProfileRequest req, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.Name)) throw new ArgumentException("名称不能为空");
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = new ProductMatchProfile
            {
                Name = req.Name.Trim(),
                Description = req.Description,
                Enable = req.Enable,
                OnMulti = NormalizeMulti(req.OnMulti),
                OnNotFound = NormalizeNotFound(req.OnNotFound),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.ProductMatchProfiles.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<ProductMatchProfile> UpdateProfileAsync(long id, UpsertProductMatchProfileRequest req, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.Name)) throw new ArgumentException("名称不能为空");
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.ProductMatchProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("匹配方案不存在");
            entity.Name = req.Name.Trim();
            entity.Description = req.Description;
            entity.Enable = req.Enable;
            entity.OnMulti = NormalizeMulti(req.OnMulti);
            entity.OnNotFound = NormalizeNotFound(req.OnNotFound);
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteProfileAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.ProductMatchProfiles.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new ArgumentException("匹配方案不存在");
            db.ProductMatchProfiles.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<ProductMatchRule> UpsertRuleAsync(long profileId, long? ruleId, UpsertProductMatchRuleRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            if (!await db.ProductMatchProfiles.AnyAsync(p => p.Id == profileId, ct))
                throw new ArgumentException("匹配方案不存在");
            if (string.IsNullOrWhiteSpace(req.TargetField))
                throw new ArgumentException("目标字段不能为空");

            ProductMatchRule entity;
            if (ruleId.HasValue)
            {
                entity = await db.ProductMatchRules.FirstOrDefaultAsync(r => r.Id == ruleId && r.ProfileId == profileId, ct)
                    ?? throw new ArgumentException("规则不存在");
            }
            else
            {
                entity = new ProductMatchRule { ProfileId = profileId, CreatedAt = DateTime.UtcNow };
                db.ProductMatchRules.Add(entity);
            }

            entity.SourceField = string.IsNullOrWhiteSpace(req.SourceField) ? "rawValue" : req.SourceField.Trim();
            entity.TargetField = req.TargetField.Trim();
            entity.Operator = string.IsNullOrWhiteSpace(req.Operator) ? "eq" : req.Operator.Trim().ToLowerInvariant();
            entity.Priority = req.Priority;
            entity.Enable = req.Enable;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteRuleAsync(long ruleId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.ProductMatchRules.FirstOrDefaultAsync(r => r.Id == ruleId, ct)
                ?? throw new ArgumentException("规则不存在");
            db.ProductMatchRules.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<ProductMatchResult> MatchAsync(long profileId, ProductMatchContext ctx, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var profile = await db.ProductMatchProfiles.AsNoTracking()
                .Include(p => p.Rules)
                .FirstOrDefaultAsync(p => p.Id == profileId, ct)
                ?? throw new ArgumentException("匹配方案不存在");

            if (!profile.Enable)
                return Fail("匹配方案已禁用");

            var rules = profile.Rules.Where(r => r.Enable).OrderByDescending(r => r.Priority).ThenBy(r => r.Id).ToList();
            if (rules.Count == 0)
                return Fail("匹配方案无启用规则");

            foreach (var rule in rules)
            {
                var sourceVal = ResolveSource(ctx, rule.SourceField);
                if (string.IsNullOrWhiteSpace(sourceVal)) continue;

                var candidates = await QueryCandidatesAsync(db, rule, sourceVal.Trim(), ct);
                if (candidates.Count == 0) continue;

                if (candidates.Count > 1)
                {
                    var multi = profile.OnMulti?.Trim() ?? "Latest";
                    if (string.Equals(multi, "Error", StringComparison.OrdinalIgnoreCase))
                    {
                        return new ProductMatchResult
                        {
                            Success = false,
                            CandidateIds = candidates.Select(c => c.Id).ToList(),
                            MatchedByRule = Describe(rule),
                            Message = $"规则命中 {candidates.Count} 个产品，策略=Error"
                        };
                    }
                    if (string.Equals(multi, "First", StringComparison.OrdinalIgnoreCase))
                        candidates = candidates.OrderBy(c => c.Id).Take(1).ToList();
                    else
                        candidates = candidates.OrderByDescending(c => c.Id).Take(1).ToList();
                }

                var product = candidates[0];
                _logger.LogInformation(
                    "【产品匹配】Profile={Profile} Rule={Rule} ProductId={Id} Code={Code}",
                    profileId, Describe(rule), product.Id, product.ProductCode);

                return new ProductMatchResult
                {
                    Success = true,
                    Product = product,
                    ProductTypeId = product.ProductTypeId,
                    MatchedByRule = Describe(rule),
                    CandidateIds = new List<long> { product.Id },
                    Message = $"命中产品 #{product.Id}"
                };
            }

            return HandleNotFound(profile.OnNotFound);
        }

        private static ProductMatchResult HandleNotFound(string? onNotFound)
        {
            var mode = onNotFound?.Trim() ?? "AlarmOnly";
            if (string.Equals(mode, "Ignore", StringComparison.OrdinalIgnoreCase))
                return new ProductMatchResult { Success = false, Message = "未命中产品（Ignore）" };
            if (string.Equals(mode, "Reject", StringComparison.OrdinalIgnoreCase))
                return new ProductMatchResult { Success = false, Message = "未命中产品（Reject）" };
            return new ProductMatchResult { Success = false, Message = "未命中产品（AlarmOnly）" };
        }

        private static ProductMatchResult Fail(string msg) => new() { Success = false, Message = msg };

        private static string? ResolveSource(ProductMatchContext ctx, string sourceField)
        {
            var key = sourceField?.Trim() ?? "rawValue";
            if (string.Equals(key, "rawValue", StringComparison.OrdinalIgnoreCase))
                return ctx.RawValue;
            if (key.StartsWith("field:", StringComparison.OrdinalIgnoreCase))
            {
                var f = key[6..];
                return ctx.Fields.TryGetValue(f, out var v) ? v : null;
            }
            if (key.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
            {
                var a = key[5..];
                return ctx.Attributes.TryGetValue(a, out var v) ? v : null;
            }
            // 裸字段名：先 Fields 再 Attributes
            if (ctx.Fields.TryGetValue(key, out var fv)) return fv;
            if (ctx.Attributes.TryGetValue(key, out var av)) return av;
            return null;
        }

        private static async Task<List<ProductEntity>> QueryCandidatesAsync(
            DeviceCollectionDbContext db, ProductMatchRule rule, string value, CancellationToken ct)
        {
            var target = rule.TargetField.Trim();
            var op = (rule.Operator ?? "eq").Trim().ToLowerInvariant();

            if (string.Equals(target, "Product.Code", StringComparison.OrdinalIgnoreCase)
                || string.Equals(target, "Product.ProductCode", StringComparison.OrdinalIgnoreCase)
                || string.Equals(target, "Product.Name", StringComparison.OrdinalIgnoreCase))
            {
                IQueryable<ProductEntity> q = db.Products.AsNoTracking();
                if (op == "in")
                {
                    var set = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    q = q.Where(p => p.ProductCode != null && set.Contains(p.ProductCode));
                }
                else if (op == "contains")
                    q = q.Where(p => p.ProductCode != null && p.ProductCode.Contains(value));
                else if (op == "ne")
                    q = q.Where(p => p.ProductCode != value);
                else
                    q = q.Where(p => p.ProductCode == value);
                return await q.OrderByDescending(p => p.Id).Take(20).ToListAsync(ct);
            }

            if (string.Equals(target, "Product.Id", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(value, out var id)) return new List<ProductEntity>();
                var p = await db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                return p == null ? new List<ProductEntity>() : new List<ProductEntity> { p };
            }

            if (string.Equals(target, "ProductType.Name", StringComparison.OrdinalIgnoreCase))
            {
                var typeIds = await db.ProductTypes.AsNoTracking()
                    .Where(t => t.Name == value)
                    .Select(t => t.Id)
                    .ToListAsync(ct);
                if (typeIds.Count == 0) return new List<ProductEntity>();
                return await db.Products.AsNoTracking()
                    .Where(p => typeIds.Contains(p.ProductTypeId))
                    .OrderByDescending(p => p.Id)
                    .Take(20)
                    .ToListAsync(ct);
            }

            if (target.StartsWith("ProductAttr:", StringComparison.OrdinalIgnoreCase)
                || target.StartsWith("attr:", StringComparison.OrdinalIgnoreCase))
            {
                var attrKey = target.Contains(':') ? target[(target.IndexOf(':') + 1)..].Trim() : target;
                var defIds = await db.ProductAttributeDefinitions.AsNoTracking()
                    .Where(d => d.AttributeKey == attrKey)
                    .Select(d => d.Id)
                    .ToListAsync(ct);
                if (defIds.Count == 0) return new List<ProductEntity>();

                var productIds = await db.ProductAttributeValues.AsNoTracking()
                    .Where(v => defIds.Contains(v.AttributeDefinitionId) && v.AttributeValue == value)
                    .Select(v => v.ProductId)
                    .Distinct()
                    .Take(20)
                    .ToListAsync(ct);
                if (productIds.Count == 0) return new List<ProductEntity>();
                return await db.Products.AsNoTracking()
                    .Where(p => productIds.Contains(p.Id))
                    .OrderByDescending(p => p.Id)
                    .ToListAsync(ct);
            }

            return new List<ProductEntity>();
        }

        private static string Describe(ProductMatchRule r) =>
            $"{r.SourceField}->{r.TargetField}({r.Operator})#{r.Id}";

        private static string NormalizeMulti(string? v) =>
            string.Equals(v, "First", StringComparison.OrdinalIgnoreCase) ? "First"
            : string.Equals(v, "Error", StringComparison.OrdinalIgnoreCase) ? "Error"
            : "Latest";

        private static string NormalizeNotFound(string? v) =>
            string.Equals(v, "Reject", StringComparison.OrdinalIgnoreCase) ? "Reject"
            : string.Equals(v, "Ignore", StringComparison.OrdinalIgnoreCase) ? "Ignore"
            : "AlarmOnly";
    }
}
