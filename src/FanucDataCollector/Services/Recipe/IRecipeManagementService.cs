using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Services.Recipe
{
    public interface IRecipeManagementService
    {
        Task<List<ProcessRecipe>> ListRecipesAsync(long? productTypeId, bool? enable, string? recipeKind, CancellationToken ct = default);
        Task<ProcessRecipe?> GetRecipeAsync(long id, bool includeChildren = true, CancellationToken ct = default);
        Task<ProcessRecipe> CreateRecipeAsync(CreateRecipeRequest req, CancellationToken ct = default);
        Task<ProcessRecipe> UpdateRecipeAsync(long id, UpdateRecipeRequest req, CancellationToken ct = default);
        Task DeleteRecipeAsync(long id, CancellationToken ct = default);

        Task<List<RecipeMatchCondition>> ListConditionsAsync(long recipeId, CancellationToken ct = default);
        Task<RecipeMatchCondition> CreateConditionAsync(long recipeId, UpsertConditionRequest req, CancellationToken ct = default);
        Task<RecipeMatchCondition> UpdateConditionAsync(long id, UpsertConditionRequest req, CancellationToken ct = default);
        Task DeleteConditionAsync(long id, CancellationToken ct = default);

        Task<List<RecipeParameter>> ListParametersAsync(long recipeId, CancellationToken ct = default);
        /// <summary>特定配方返回「通用结构 + 覆盖/附加」的有效参数视图</summary>
        Task<List<EffectiveRecipeParameter>> ListEffectiveParametersAsync(long recipeId, CancellationToken ct = default);
        Task<RecipeParameter> CreateParameterAsync(long recipeId, UpsertParameterRequest req, CancellationToken ct = default);
        Task<RecipeParameter> UpdateParameterAsync(long id, UpsertParameterRequest req, CancellationToken ct = default);
        Task DeleteParameterAsync(long id, CancellationToken ct = default);
    }

    public class CreateRecipeRequest
    {
        public string Name { get; set; } = string.Empty;
        public long ProductTypeId { get; set; }
        /// <summary>Template / Specific，默认 Template</summary>
        public string RecipeKind { get; set; } = "Template";
        /// <summary>Specific 必填：通用配方 ID</summary>
        public long? ParentRecipeId { get; set; }
        public int Version { get; set; } = 1;
        public int Priority { get; set; }
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
    }

    public class UpdateRecipeRequest
    {
        public string? Name { get; set; }
        public long? ProductTypeId { get; set; }
        public string? RecipeKind { get; set; }
        public long? ParentRecipeId { get; set; }
        public int? Version { get; set; }
        public int? Priority { get; set; }
        public bool? Enable { get; set; }
        public string? Description { get; set; }
    }

    public class UpsertConditionRequest
    {
        public string AttributeKey { get; set; } = string.Empty;
        public string Operator { get; set; } = "eq";
        public string AttributeValue { get; set; } = string.Empty;
        public int DisplayOrder { get; set; }
    }

    public class UpsertParameterRequest
    {
        /// <summary>覆盖通用配方参数时填写</summary>
        public long? SourceParameterId { get; set; }
        public long? SignalConfigId { get; set; }
        public string? DeviceName { get; set; }
        public string? AddressType { get; set; }
        public int? Address { get; set; }
        public string? SignalLabel { get; set; }
        public string ValueText { get; set; } = string.Empty;
        public int SortOrder { get; set; }
    }

    /// <summary>有效参数（通用结构合并特定覆盖后）</summary>
    public class EffectiveRecipeParameter
    {
        public long? Id { get; set; }
        public long RecipeId { get; set; }
        public long? TemplateParameterId { get; set; }
        public long? SourceParameterId { get; set; }
        public bool Inherited { get; set; }
        public bool Overridden { get; set; }
        public long? SignalConfigId { get; set; }
        public string? DeviceName { get; set; }
        public string? AddressType { get; set; }
        public int? Address { get; set; }
        public string? SignalLabel { get; set; }
        public string ValueText { get; set; } = string.Empty;
        public string? TemplateValueText { get; set; }
        public int SortOrder { get; set; }
    }
}
