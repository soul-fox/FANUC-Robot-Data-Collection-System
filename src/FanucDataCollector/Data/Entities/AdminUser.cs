namespace FanucDataCollector.Data.Entities
{
    /// <summary>总后台登录用户。系统仅允许一个 IsSuperAdmin=true。</summary>
    public class AdminUser
    {
        public long Id { get; set; }
        public string Username { get; set; } = string.Empty;
        public string PasswordHash { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public bool IsSuperAdmin { get; set; }
        public bool Enable { get; set; } = true;
        /// <summary>使用用户可访问的一级菜单 key JSON，如 ["monitor","work-order"]。超管忽略。</summary>
        public string? AllowedPagesJson { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
