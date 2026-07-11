using System.ComponentModel.DataAnnotations;

namespace FanucDataCollector.Controllers.Models
{
    // ==================== 请求模型 ====================

    /// <summary>
    /// 绑定产品到主会话请求
    /// </summary>
    public class BindProductToSessionRequest
    {
        /// <summary>会话ID（必填）</summary>
        [Required(ErrorMessage = "SessionId 不能为空")]
        [StringLength(64, MinimumLength = 1, ErrorMessage = "SessionId 长度不合法")]
        public string SessionId { get; set; } = string.Empty;

        /// <summary>产品类型ID（必填，大于0）</summary>
        [Range(1, long.MaxValue, ErrorMessage = "ProductTypeId 必须大于 0")]
        public long ProductTypeId { get; set; }

        /// <summary>产品编码（必填）</summary>
        [Required(ErrorMessage = "ProductCode 不能为空")]
        [StringLength(100, MinimumLength = 1, ErrorMessage = "ProductCode 长度不合法")]
        public string ProductCode { get; set; } = string.Empty;

        /// <summary>产品属性（可选）</summary>
        public Dictionary<string, string>? Attributes { get; set; }

        /// <summary>
        /// 覆盖策略（当会话已绑定产品时）：
        /// Reject（默认）= 拒绝覆盖
        /// Override      = 强制覆盖
        /// </summary>
        public string OverrideStrategy { get; set; } = "Reject";

        /// <summary>
        /// 已结束会话处理策略：
        /// Reject（默认）= 拒绝绑定
        /// Allow         = 允许补绑定
        /// </summary>
        public string FinishedSessionStrategy { get; set; } = "Reject";
    }

    /// <summary>
    /// 绑定产品到 RecordingWindow 请求
    /// </summary>
    public class BindProductToWindowRequest
    {
        /// <summary>快照ID（必填，大于0）</summary>
        [Range(1, long.MaxValue, ErrorMessage = "SnapshotId 必须大于 0")]
        public long SnapshotId { get; set; }

        /// <summary>产品类型ID（必填，大于0）</summary>
        [Range(1, long.MaxValue, ErrorMessage = "ProductTypeId 必须大于 0")]
        public long ProductTypeId { get; set; }

        /// <summary>产品编码（必填）</summary>
        [Required(ErrorMessage = "ProductCode 不能为空")]
        [StringLength(100, MinimumLength = 1, ErrorMessage = "ProductCode 长度不合法")]
        public string ProductCode { get; set; } = string.Empty;

        /// <summary>产品属性（可选）</summary>
        public Dictionary<string, string>? Attributes { get; set; }

        /// <summary>覆盖策略：Reject / Override</summary>
        public string OverrideStrategy { get; set; } = "Reject";
    }

    // ==================== 响应模型 ====================

    /// <summary>
    /// 产品绑定结果
    /// </summary>
    public class BindProductResult
    {
        public long ProductId { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string SessionId { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty; // Created / Existing / Overridden
    }

    /// <summary>
    /// 产品详情响应
    /// </summary>
    public class ProductDetailResult
    {
        public long Id { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public DateTime CreatedAt { get; set; }
        public string ProductTypeName { get; set; } = string.Empty;
        public Dictionary<string, string> Attributes { get; set; } = new();
    }
}