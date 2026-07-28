namespace FanucDataCollector.Data.Entities
{
    /// <summary>
    /// 工艺配方。
    /// RecipeKind=Template 通用配方（定义参数结构）；Specific 特定配方（继承通用配方，可覆盖值/另加参数）。
    /// </summary>
    public class ProcessRecipe
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public long ProductTypeId { get; set; }
        /// <summary>Template=通用配方；Specific=特定配方</summary>
        public string RecipeKind { get; set; } = "Template";
        /// <summary>特定配方指向的通用配方 ID</summary>
        public long? ParentRecipeId { get; set; }
        public int Version { get; set; } = 1;
        public int Priority { get; set; }
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ProcessRecipe? ParentRecipe { get; set; }
        public ICollection<ProcessRecipe> ChildRecipes { get; set; } = new List<ProcessRecipe>();
        public ICollection<RecipeMatchCondition> MatchConditions { get; set; } = new List<RecipeMatchCondition>();
        public ICollection<RecipeParameter> Parameters { get; set; } = new List<RecipeParameter>();
    }
}
