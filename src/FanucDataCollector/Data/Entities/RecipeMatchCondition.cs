namespace FanucDataCollector.Data.Entities
{
    /// <summary>工艺配方匹配条件（eq / ne / in）</summary>
    public class RecipeMatchCondition
    {
        public long Id { get; set; }
        public long RecipeId { get; set; }
        public string AttributeKey { get; set; } = string.Empty;
        public string Operator { get; set; } = "eq";
        public string AttributeValue { get; set; } = string.Empty;
        public int DisplayOrder { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProcessRecipe Recipe { get; set; } = null!;
    }
}
