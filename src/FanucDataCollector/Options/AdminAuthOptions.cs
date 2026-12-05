namespace FanucDataCollector.Options
{
    /// <summary>
    /// 总后台登录。默认不强制全 API 鉴权，避免线边/大屏/上游受影响；
    /// 用户管理接口始终在「已有用户」后需要登录。
    /// </summary>
    public class AdminAuthOptions
    {
        public const string SectionName = "AdminAuth";

        /// <summary>总开关：false 时等同旧版（无登录）。建议生产 true。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>JWT 签名密钥，至少 32 字符；部署时请修改。</summary>
        public string JwtSecret { get; set; } = "FanucDataCollector-AdminAuth-ChangeMe-32chars!";

        public string JwtIssuer { get; set; } = "FanucDataCollector";
        public string JwtAudience { get; set; } = "FanucAdmin";
        public int TokenExpireHours { get; set; } = 12;

        /// <summary>
        /// true：除白名单外所有 /api 需 JWT（更严，需确认线边/大屏白名单）。
        /// false（默认）：仅 /api/admin/** 需登录，其它 API 保持原样，不影响现有功能。
        /// </summary>
        public bool EnforceAllApi { get; set; } = false;

        /// <summary>EnforceAllApi=true 时的匿名前缀（路径小写比较）。</summary>
        public string[] AnonymousPathPrefixes { get; set; } =
        {
            "/api/auth",
            "/api/modules",
            "/api/upstream",
            "/api/health",
            "/api/sub-frontends/",
            "/api/big-screens/by-code",
            "/api/big-screen/",
            "/hubs/",
            "/media/",
            "/swagger"
        };
    }
}
