namespace FanucDataCollector.Data.Entities
{
    /// <summary>产品匹配方案：原始值 → 产品（入口无关，可配置）</summary>
    public class ProductMatchProfile
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool Enable { get; set; } = true;
        /// <summary>Latest / First / Error</summary>
        public string OnMulti { get; set; } = "Latest";
        /// <summary>AlarmOnly / Reject / Ignore</summary>
        public string OnNotFound { get; set; } = "AlarmOnly";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<ProductMatchRule> Rules { get; set; } = new List<ProductMatchRule>();
    }

    public class ProductMatchRule
    {
        public long Id { get; set; }
        public long ProfileId { get; set; }
        /// <summary>rawValue / field:xxx / attr:xxx</summary>
        public string SourceField { get; set; } = "rawValue";
        /// <summary>Product.Code / Product.Name / Product.Id / ProductAttr:key / ProductType.Name</summary>
        public string TargetField { get; set; } = "Product.Code";
        public string Operator { get; set; } = "eq";
        public int Priority { get; set; }
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProductMatchProfile Profile { get; set; } = null!;
    }
}
