using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.Recipe
{
    public class RecipeManagementService : IRecipeManagementService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<RecipeManagementService> _logger;

        public RecipeManagementService(IServiceScopeFactory scopeFactory, ILogger<RecipeManagementService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        private DeviceCollectionDbContext Db(IServiceScope scope) =>
            scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

        public async Task<List<ProcessRecipe>> ListRecipesAsync(
            long? productTypeId, bool? enable, string? recipeKind, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var q = db.ProcessRecipes.AsNoTracking().AsQueryable();
            if (productTypeId.HasValue) q = q.Where(r => r.ProductTypeId == productTypeId.Value);
            if (enable.HasValue) q = q.Where(r => r.Enable == enable.Value);
            if (!string.IsNullOrWhiteSpace(recipeKind))
            {
                var kind = NormalizeKind(recipeKind);
                q = q.Where(r => r.RecipeKind == kind);
            }
            return await q
                .OrderBy(r => r.RecipeKind == "Template" ? 0 : 1)
                .ThenByDescending(r => r.Priority)
                .ThenByDescending(r => r.Version)
                .ThenBy(r => r.Id)
                .ToListAsync(ct);
        }

        public async Task<ProcessRecipe?> GetRecipeAsync(long id, bool includeChildren = true, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var q = db.ProcessRecipes.AsNoTracking().AsQueryable();
            if (includeChildren)
            {
                q = q.Include(r => r.MatchConditions.OrderBy(c => c.DisplayOrder))
                     .Include(r => r.Parameters.OrderBy(p => p.SortOrder));
            }
            return await q.FirstOrDefaultAsync(r => r.Id == id, ct);
        }

        public async Task<ProcessRecipe> CreateRecipeAsync(CreateRecipeRequest req, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                throw new InvalidOperationException("配方名称必填");
            if (req.ProductTypeId <= 0)
                throw new InvalidOperationException("产品类型必填");

            var kind = NormalizeKind(req.RecipeKind);

            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            if (!await db.ProductTypes.AnyAsync(t => t.Id == req.ProductTypeId, ct))
                throw new InvalidOperationException("产品类型不存在");

            long? parentId = null;
            if (kind == "Specific")
            {
                if (!req.ParentRecipeId.HasValue || req.ParentRecipeId.Value <= 0)
                    throw new InvalidOperationException("特定配方必须选择通用配方");
                var parent = await db.ProcessRecipes.AsNoTracking()
                    .FirstOrDefaultAsync(r => r.Id == req.ParentRecipeId.Value, ct)
                    ?? throw new InvalidOperationException("通用配方不存在");
                if (!string.Equals(parent.RecipeKind, "Template", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("父配方必须是通用配方");
                if (parent.ProductTypeId != req.ProductTypeId)
                    throw new InvalidOperationException("特定配方与通用配方的产品类型须一致");
                parentId = parent.Id;
            }

            var entity = new ProcessRecipe
            {
                Name = req.Name.Trim(),
                ProductTypeId = req.ProductTypeId,
                RecipeKind = kind,
                ParentRecipeId = parentId,
                Version = req.Version <= 0 ? 1 : req.Version,
                Priority = req.Priority,
                Enable = req.Enable,
                Description = req.Description,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.ProcessRecipes.Add(entity);
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("创建工艺配方 {RecipeId} {Name} Kind={Kind}", entity.Id, entity.Name, kind);
            return entity;
        }

        public async Task<ProcessRecipe> UpdateRecipeAsync(long id, UpdateRecipeRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var entity = await db.ProcessRecipes.FirstOrDefaultAsync(r => r.Id == id, ct)
                ?? throw new KeyNotFoundException("配方不存在");

            if (!string.IsNullOrWhiteSpace(req.Name)) entity.Name = req.Name.Trim();
            if (req.ProductTypeId.HasValue)
            {
                if (!await db.ProductTypes.AnyAsync(t => t.Id == req.ProductTypeId.Value, ct))
                    throw new InvalidOperationException("产品类型不存在");
                entity.ProductTypeId = req.ProductTypeId.Value;
            }

            var kind = !string.IsNullOrWhiteSpace(req.RecipeKind)
                ? NormalizeKind(req.RecipeKind)
                : entity.RecipeKind;
            entity.RecipeKind = kind;

            if (kind == "Template")
            {
                entity.ParentRecipeId = null;
            }
            else
            {
                var parentId = req.ParentRecipeId ?? entity.ParentRecipeId;
                if (!parentId.HasValue || parentId.Value <= 0)
                    throw new InvalidOperationException("特定配方必须选择通用配方");
                var parent = await db.ProcessRecipes.AsNoTracking()
                    .FirstOrDefaultAsync(r => r.Id == parentId.Value, ct)
                    ?? throw new InvalidOperationException("通用配方不存在");
                if (!string.Equals(parent.RecipeKind, "Template", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("父配方必须是通用配方");
                if (parent.ProductTypeId != entity.ProductTypeId)
                    throw new InvalidOperationException("特定配方与通用配方的产品类型须一致");
                if (parent.Id == entity.Id)
                    throw new InvalidOperationException("不能将自身设为父配方");
                entity.ParentRecipeId = parent.Id;
            }

            if (req.Version.HasValue) entity.Version = req.Version.Value;
            if (req.Priority.HasValue) entity.Priority = req.Priority.Value;
            if (req.Enable.HasValue) entity.Enable = req.Enable.Value;
            if (req.Description != null) entity.Description = req.Description;
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteRecipeAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            if (await db.ProcessRecipes.AnyAsync(r => r.ParentRecipeId == id, ct))
                throw new InvalidOperationException("仍有特定配方继承此通用配方，无法删除");

            var entity = await db.ProcessRecipes
                .Include(r => r.MatchConditions)
                .Include(r => r.Parameters)
                .FirstOrDefaultAsync(r => r.Id == id, ct)
                ?? throw new KeyNotFoundException("配方不存在");
            db.ProcessRecipes.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<List<RecipeMatchCondition>> ListConditionsAsync(long recipeId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            return await db.RecipeMatchConditions.AsNoTracking()
                .Where(c => c.RecipeId == recipeId)
                .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id)
                .ToListAsync(ct);
        }

        public async Task<RecipeMatchCondition> CreateConditionAsync(long recipeId, UpsertConditionRequest req, CancellationToken ct = default)
        {
            ValidateCondition(req);
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var recipe = await db.ProcessRecipes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recipeId, ct)
                ?? throw new KeyNotFoundException("配方不存在");

            if (string.Equals(recipe.RecipeKind, "Template", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("通用配方（参数模板）不配置匹配条件；请在产品类型的「工艺数值」中为取值方案配置条件。");

            var key = req.AttributeKey.Trim();
            var attrOk = await db.ProductAttributeDefinitions.AsNoTracking()
                .AnyAsync(a => a.ProductTypeId == recipe.ProductTypeId && a.AttributeKey == key, ct);
            if (!attrOk)
                throw new InvalidOperationException(
                    $"属性 Key「{key}」不在该产品类型的属性定义中。请先在产品类型「属性管理」中配置，再用于筛选。");

            var entity = new RecipeMatchCondition
            {
                RecipeId = recipeId,
                AttributeKey = key,
                Operator = NormalizeOperator(req.Operator),
                AttributeValue = req.AttributeValue.Trim(),
                DisplayOrder = req.DisplayOrder,
                CreatedAt = DateTime.UtcNow
            };
            db.RecipeMatchConditions.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<RecipeMatchCondition> UpdateConditionAsync(long id, UpsertConditionRequest req, CancellationToken ct = default)
        {
            ValidateCondition(req);
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var entity = await db.RecipeMatchConditions.FirstOrDefaultAsync(c => c.Id == id, ct)
                ?? throw new KeyNotFoundException("匹配条件不存在");
            entity.AttributeKey = req.AttributeKey.Trim();
            entity.Operator = NormalizeOperator(req.Operator);
            entity.AttributeValue = req.AttributeValue.Trim();
            entity.DisplayOrder = req.DisplayOrder;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteConditionAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var entity = await db.RecipeMatchConditions.FirstOrDefaultAsync(c => c.Id == id, ct)
                ?? throw new KeyNotFoundException("匹配条件不存在");
            db.RecipeMatchConditions.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task<List<RecipeParameter>> ListParametersAsync(long recipeId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            return await db.RecipeParameters.AsNoTracking()
                .Where(p => p.RecipeId == recipeId)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
                .ToListAsync(ct);
        }

        public async Task<List<EffectiveRecipeParameter>> ListEffectiveParametersAsync(long recipeId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var recipe = await db.ProcessRecipes.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == recipeId, ct)
                ?? throw new KeyNotFoundException("配方不存在");

            var own = await db.RecipeParameters.AsNoTracking()
                .Where(p => p.RecipeId == recipeId)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
                .ToListAsync(ct);

            // 通用配方：自身参数即结构
            if (!string.Equals(recipe.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase)
                || !recipe.ParentRecipeId.HasValue)
            {
                return own.Select(p => ToEffective(p, recipeId, inherited: false, overridden: false, templateValue: null)).ToList();
            }

            var templateParams = await db.RecipeParameters.AsNoTracking()
                .Where(p => p.RecipeId == recipe.ParentRecipeId.Value)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
                .ToListAsync(ct);

            var overrides = own
                .Where(p => p.SourceParameterId.HasValue)
                .GroupBy(p => p.SourceParameterId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());

            var result = new List<EffectiveRecipeParameter>();
            foreach (var tp in templateParams)
            {
                if (overrides.TryGetValue(tp.Id, out var ov))
                {
                    result.Add(new EffectiveRecipeParameter
                    {
                        Id = ov.Id,
                        RecipeId = recipeId,
                        TemplateParameterId = tp.Id,
                        SourceParameterId = tp.Id,
                        Inherited = true,
                        Overridden = true,
                        SignalConfigId = ov.SignalConfigId ?? tp.SignalConfigId,
                        DeviceName = !string.IsNullOrWhiteSpace(ov.DeviceName) ? ov.DeviceName : tp.DeviceName,
                        AddressType = !string.IsNullOrWhiteSpace(ov.AddressType) ? ov.AddressType : tp.AddressType,
                        Address = ov.Address ?? tp.Address,
                        SignalLabel = !string.IsNullOrWhiteSpace(ov.SignalLabel) ? ov.SignalLabel : tp.SignalLabel,
                        ValueText = ov.ValueText,
                        TemplateValueText = tp.ValueText,
                        SortOrder = ov.SortOrder != 0 ? ov.SortOrder : tp.SortOrder
                    });
                }
                else
                {
                    result.Add(ToEffective(tp, recipeId, inherited: true, overridden: false, templateValue: tp.ValueText));
                    result[^1].TemplateParameterId = tp.Id;
                    result[^1].Id = null; // 尚未覆盖，无自身行 ID
                }
            }

            // 特定配方单独追加的参数（不继承）
            foreach (var extra in own.Where(p => !p.SourceParameterId.HasValue))
            {
                result.Add(ToEffective(extra, recipeId, inherited: false, overridden: false, templateValue: null));
            }

            return result;
        }

        public async Task<RecipeParameter> CreateParameterAsync(long recipeId, UpsertParameterRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var recipe = await db.ProcessRecipes.FirstOrDefaultAsync(r => r.Id == recipeId, ct)
                ?? throw new KeyNotFoundException("配方不存在");

            // 特定配方（取值方案）只允许覆盖通用参数值，不可新增独立参数结构
            if (string.Equals(recipe.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase)
                && (!req.SourceParameterId.HasValue || req.SourceParameterId.Value <= 0))
            {
                throw new InvalidOperationException(
                    "取值方案只能覆盖通用配方中的参数值，不能新增参数项。请在「工艺配方」中维护参数结构。");
            }

            var normalized = await NormalizeParameterAsync(db, recipe, req, ct);

            // 同一特定配方对同一通用参数只保留一条覆盖
            if (normalized.SourceParameterId.HasValue)
            {
                var exists = await db.RecipeParameters
                    .FirstOrDefaultAsync(p => p.RecipeId == recipeId && p.SourceParameterId == normalized.SourceParameterId, ct);
                if (exists != null)
                {
                    exists.SignalConfigId = normalized.SignalConfigId;
                    exists.DeviceName = normalized.DeviceName;
                    exists.AddressType = normalized.AddressType;
                    exists.Address = normalized.Address;
                    exists.SignalLabel = normalized.SignalLabel;
                    exists.ValueText = normalized.ValueText;
                    exists.SortOrder = req.SortOrder;
                    await db.SaveChangesAsync(ct);
                    return exists;
                }
            }

            var entity = new RecipeParameter
            {
                RecipeId = recipeId,
                SourceParameterId = normalized.SourceParameterId,
                SignalConfigId = normalized.SignalConfigId,
                DeviceName = normalized.DeviceName,
                AddressType = normalized.AddressType,
                Address = normalized.Address,
                SignalLabel = normalized.SignalLabel,
                ValueText = normalized.ValueText,
                SortOrder = req.SortOrder,
                CreatedAt = DateTime.UtcNow
            };
            db.RecipeParameters.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<RecipeParameter> UpdateParameterAsync(long id, UpsertParameterRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var entity = await db.RecipeParameters.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new KeyNotFoundException("参数项不存在");
            var recipe = await db.ProcessRecipes.FirstOrDefaultAsync(r => r.Id == entity.RecipeId, ct)
                ?? throw new KeyNotFoundException("配方不存在");

            var normalized = await NormalizeParameterAsync(db, recipe, req, ct);
            entity.SourceParameterId = normalized.SourceParameterId;
            entity.SignalConfigId = normalized.SignalConfigId;
            entity.DeviceName = normalized.DeviceName;
            entity.AddressType = normalized.AddressType;
            entity.Address = normalized.Address;
            entity.SignalLabel = normalized.SignalLabel;
            entity.ValueText = normalized.ValueText;
            entity.SortOrder = req.SortOrder;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteParameterAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = Db(scope);
            var entity = await db.RecipeParameters.FirstOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new KeyNotFoundException("参数项不存在");
            db.RecipeParameters.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        private static void ValidateCondition(UpsertConditionRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.AttributeKey))
                throw new InvalidOperationException("属性 Key 必填");
            if (string.IsNullOrWhiteSpace(req.AttributeValue))
                throw new InvalidOperationException("匹配值必填");
            var op = NormalizeOperator(req.Operator);
            if (op is not ("eq" or "ne" or "in"))
                throw new InvalidOperationException("运算符仅支持 eq / ne / in");
        }

        private static async Task<NormalizedParameter> NormalizeParameterAsync(
            DeviceCollectionDbContext db,
            ProcessRecipe recipe,
            UpsertParameterRequest req,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(req.ValueText))
                throw new InvalidOperationException("写入值必填");

            long? sourceParameterId = null;
            if (req.SourceParameterId.HasValue && req.SourceParameterId.Value > 0)
            {
                if (!string.Equals(recipe.RecipeKind, "Specific", StringComparison.OrdinalIgnoreCase)
                    || !recipe.ParentRecipeId.HasValue)
                    throw new InvalidOperationException("仅特定配方可覆盖通用参数");

                var src = await db.RecipeParameters.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == req.SourceParameterId.Value && p.RecipeId == recipe.ParentRecipeId.Value, ct)
                    ?? throw new InvalidOperationException("要覆盖的通用参数不存在");
                sourceParameterId = src.Id;

                // 覆盖时可只改值，地址结构默认继承通用
                if ((!req.SignalConfigId.HasValue || req.SignalConfigId.Value <= 0)
                    && string.IsNullOrWhiteSpace(req.DeviceName)
                    && string.IsNullOrWhiteSpace(req.AddressType))
                {
                    return new NormalizedParameter
                    {
                        SourceParameterId = sourceParameterId,
                        SignalConfigId = src.SignalConfigId,
                        DeviceName = src.DeviceName,
                        AddressType = src.AddressType,
                        Address = src.Address,
                        SignalLabel = string.IsNullOrWhiteSpace(req.SignalLabel) ? src.SignalLabel : req.SignalLabel.Trim(),
                        ValueText = req.ValueText.Trim()
                    };
                }
            }

            // 模式1：绑定采集信号配置（FANUC / SIEMENS）
            if (req.SignalConfigId.HasValue && req.SignalConfigId.Value > 0)
            {
                var fanucSig = await db.SignalFanucConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == req.SignalConfigId.Value, ct);
                if (fanucSig != null)
                {
                    var device = await db.DeviceConfigs.AsNoTracking()
                        .FirstOrDefaultAsync(d => d.Id == fanucSig.DeviceConfigId, ct);
                    return new NormalizedParameter
                    {
                        SourceParameterId = sourceParameterId,
                        SignalConfigId = fanucSig.Id,
                        DeviceName = device?.DeviceName,
                        AddressType = fanucSig.AddressType,
                        Address = fanucSig.Address,
                        SignalLabel = string.IsNullOrWhiteSpace(req.SignalLabel) ? fanucSig.SignalName : req.SignalLabel.Trim(),
                        ValueText = req.ValueText.Trim()
                    };
                }

                var s7Sig = await db.SignalSiemensConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == req.SignalConfigId.Value, ct)
                    ?? throw new InvalidOperationException("信号配置不存在");
                var s7Device = await db.DeviceConfigs.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.Id == s7Sig.DeviceConfigId, ct);
                return new NormalizedParameter
                {
                    SourceParameterId = sourceParameterId,
                    SignalConfigId = s7Sig.Id,
                    DeviceName = s7Device?.DeviceName,
                    AddressType = s7Sig.AddressType,
                    Address = s7Sig.StartByte,
                    SignalLabel = string.IsNullOrWhiteSpace(req.SignalLabel) ? s7Sig.SignalName : req.SignalLabel.Trim(),
                    ValueText = req.ValueText.Trim()
                };
            }

            // 模式2：自定义地址
            if (string.IsNullOrWhiteSpace(req.DeviceName))
                throw new InvalidOperationException("请选择信号配置，或填写设备名 + 地址类型 + 地址");
            if (string.IsNullOrWhiteSpace(req.AddressType))
                throw new InvalidOperationException("自定义地址需填写地址类型");
            if (!req.Address.HasValue || req.Address.Value <= 0)
                throw new InvalidOperationException("自定义地址编号须为正整数");

            var deviceName = req.DeviceName.Trim();
            var deviceExists = await db.DeviceConfigs.AsNoTracking()
                .AnyAsync(d => d.DeviceName == deviceName && d.Enable, ct);
            if (!deviceExists)
                throw new InvalidOperationException($"设备 {deviceName} 不存在或未启用");

            return new NormalizedParameter
            {
                SourceParameterId = sourceParameterId,
                SignalConfigId = null,
                DeviceName = deviceName,
                AddressType = req.AddressType.Trim().ToUpperInvariant(),
                Address = req.Address.Value,
                SignalLabel = string.IsNullOrWhiteSpace(req.SignalLabel) ? null : req.SignalLabel.Trim(),
                ValueText = req.ValueText.Trim()
            };
        }

        private static EffectiveRecipeParameter ToEffective(
            RecipeParameter p, long recipeId, bool inherited, bool overridden, string? templateValue) => new()
        {
            Id = p.Id,
            RecipeId = recipeId,
            TemplateParameterId = inherited ? p.Id : null,
            SourceParameterId = p.SourceParameterId,
            Inherited = inherited,
            Overridden = overridden,
            SignalConfigId = p.SignalConfigId,
            DeviceName = p.DeviceName,
            AddressType = p.AddressType,
            Address = p.Address,
            SignalLabel = p.SignalLabel,
            ValueText = p.ValueText,
            TemplateValueText = templateValue,
            SortOrder = p.SortOrder
        };

        private sealed class NormalizedParameter
        {
            public long? SourceParameterId { get; set; }
            public long? SignalConfigId { get; set; }
            public string? DeviceName { get; set; }
            public string? AddressType { get; set; }
            public int? Address { get; set; }
            public string? SignalLabel { get; set; }
            public string ValueText { get; set; } = string.Empty;
        }

        private static string NormalizeKind(string? kind)
        {
            if (string.Equals(kind, "Specific", StringComparison.OrdinalIgnoreCase)) return "Specific";
            return "Template";
        }

        private static string NormalizeOperator(string? op) =>
            string.IsNullOrWhiteSpace(op) ? "eq" : op.Trim().ToLowerInvariant();
    }
}
