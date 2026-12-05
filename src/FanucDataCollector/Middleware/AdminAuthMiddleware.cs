using System.IdentityModel.Tokens.Jwt;
using System.Text;
using FanucDataCollector.Options;
using FanucDataCollector.Services.AdminAuth;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FanucDataCollector.Middleware
{
    /// <summary>
    /// 总后台鉴权。默认 EnforceAllApi=false：仅保护 /api/admin/**，其它路径放行（线边/大屏/上游不受影响）。
    /// </summary>
    public class AdminAuthMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly AdminAuthOptions _opt;

        public AdminAuthMiddleware(RequestDelegate next, IOptions<AdminAuthOptions> opt)
        {
            _next = next;
            _opt = opt.Value;
        }

        public async Task InvokeAsync(HttpContext context, IAdminAuthService auth)
        {
            if (!_opt.Enabled)
            {
                await _next(context);
                return;
            }

            var path = context.Request.Path.Value ?? "";
            var pathLower = path.ToLowerInvariant();

            // 始终公开：登录/初始化、模块、上游、健康、Hub、媒体、Swagger
            if (IsAlwaysAnonymous(pathLower))
            {
                await _next(context);
                return;
            }

            var isAdminApi = pathLower.StartsWith("/api/admin");
            var needAuth = isAdminApi || _opt.EnforceAllApi;

            if (!needAuth)
            {
                // 可选：带了 Token 则解析到 HttpContext.User，便于日志；不强制
                TryAuthenticate(context);
                await _next(context);
                return;
            }

            if (_opt.EnforceAllApi && IsConfiguredAnonymous(pathLower))
            {
                await _next(context);
                return;
            }

            // 尚未初始化超管 / 表未建：admin API 提示初始化；避免抛库异常影响其它路径
            bool hasUsers;
            try
            {
                hasUsers = await auth.HasAnyUserAsync(context.RequestAborted);
            }
            catch
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    message = "用户表不可用，请先执行 SQL/20261105_admin_users.sql",
                    code = "AUTH_DB"
                });
                return;
            }

            if (!hasUsers && isAdminApi)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { success = false, message = "请先初始化超级管理员", code = "AUTH_BOOTSTRAP_REQUIRED" });
                return;
            }

            if (!TryAuthenticate(context))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { success = false, message = "未登录或登录已过期", code = "AUTH_REQUIRED" });
                return;
            }

            // /api/admin/users* 仅超管
            if (pathLower.StartsWith("/api/admin/users") &&
                context.User.FindFirst("isSuperAdmin")?.Value != "1")
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { success = false, message = "仅超级管理员可管理用户", code = "AUTH_FORBIDDEN" });
                return;
            }

            await _next(context);
        }

        private bool TryAuthenticate(HttpContext context)
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return false;
            var token = header["Bearer ".Length..].Trim();
            if (string.IsNullOrEmpty(token)) return false;

            try
            {
                var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(PadSecret(_opt.JwtSecret)));
                var principal = new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = _opt.JwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = _opt.JwtAudience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = key,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(2)
                }, out _);
                context.User = principal;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsAlwaysAnonymous(string pathLower) =>
            pathLower.StartsWith("/api/auth") ||
            pathLower.StartsWith("/api/modules") ||
            pathLower.StartsWith("/api/upstream") ||
            pathLower.StartsWith("/api/health") ||
            pathLower.StartsWith("/hubs/") ||
            pathLower.StartsWith("/media/") ||
            pathLower.StartsWith("/swagger");

        private bool IsConfiguredAnonymous(string pathLower)
        {
            foreach (var p in _opt.AnonymousPathPrefixes ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                var prefix = p.Trim().ToLowerInvariant();
                if (pathLower.StartsWith(prefix))
                    return true;
            }
            return false;
        }

        private static string PadSecret(string? secret)
        {
            string s;
            if (string.IsNullOrWhiteSpace(secret))
                s = "FanucDataCollector-AdminAuth-ChangeMe-32chars!";
            else
                s = secret;
            if (s.Length < 32)
                s = s.PadRight(32, '0');
            return s;
        }
    }
}
