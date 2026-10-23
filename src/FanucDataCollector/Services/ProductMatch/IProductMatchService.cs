using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Services.ProductMatch
{
    public interface IProductMatchService
    {
        Task<List<ProductMatchProfile>> ListProfilesAsync(bool? enable, CancellationToken ct = default);
        Task<ProductMatchProfile?> GetProfileAsync(long id, CancellationToken ct = default);
        Task<ProductMatchProfile> CreateProfileAsync(UpsertProductMatchProfileRequest req, CancellationToken ct = default);
        Task<ProductMatchProfile> UpdateProfileAsync(long id, UpsertProductMatchProfileRequest req, CancellationToken ct = default);
        Task DeleteProfileAsync(long id, CancellationToken ct = default);

        Task<ProductMatchRule> UpsertRuleAsync(long profileId, long? ruleId, UpsertProductMatchRuleRequest req, CancellationToken ct = default);
        Task DeleteRuleAsync(long ruleId, CancellationToken ct = default);

        /// <summary>按方案把上下文字段匹配到产品。</summary>
        Task<ProductMatchResult> MatchAsync(long profileId, ProductMatchContext ctx, CancellationToken ct = default);
    }

    public class ProductMatchContext
    {
        /// <summary>设备地址/信号读到的原始字符串</summary>
        public string? RawValue { get; set; }
        /// <summary>映射后的标准字段（orderNo、productCode…）</summary>
        public Dictionary<string, string> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>属性字典</summary>
        public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class ProductMatchResult
    {
        public bool Success { get; set; }
        public Data.Entities.Product? Product { get; set; }
        public long? ProductTypeId { get; set; }
        public string? MatchedByRule { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<long> CandidateIds { get; set; } = new();
    }

    public class UpsertProductMatchProfileRequest
    {
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool Enable { get; set; } = true;
        public string OnMulti { get; set; } = "Latest";
        public string OnNotFound { get; set; } = "AlarmOnly";
    }

    public class UpsertProductMatchRuleRequest
    {
        public string SourceField { get; set; } = "rawValue";
        public string TargetField { get; set; } = "Product.Code";
        public string Operator { get; set; } = "eq";
        public int Priority { get; set; }
        public bool Enable { get; set; } = true;
    }
}
