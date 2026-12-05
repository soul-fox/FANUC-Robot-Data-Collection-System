using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FanucDataCollector.Data.Entities
{
    /// <summary>动作流（动作库）：画布编排，供触发规则 / 子前端控件引用</summary>
    [Table("action_flows")]
    public class ActionFlow
    {
        [Key]
        public long Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public bool Enable { get; set; } = true;

        public string? Description { get; set; }

        /// <summary>逗号分隔标签</summary>
        public string? Tags { get; set; }

        /// <summary>画布图 JSON：{ nodes, edges }</summary>
        public string? GraphJson { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
