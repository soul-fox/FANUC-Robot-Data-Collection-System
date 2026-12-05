using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options;
using FanucDataCollector.Services.AdminAuth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/auth")]
    [Produces("application/json")]
    public class AdminAuthController : ControllerBase
    {
        private readonly IAdminAuthService _auth;
        private readonly AdminAuthOptions _opt;

        public AdminAuthController(IAdminAuthService auth, IOptions<AdminAuthOptions> opt)
        {
            _auth = auth;
            _opt = opt.Value;
        }

        /// <summary>前端据此决定：显示初始化超管 / 登录 / 跳过鉴权</summary>
        [HttpGet("status")]
        public async Task<IActionResult> Status(CancellationToken ct)
        {
            try
            {
                var hasUsers = await _auth.HasAnyUserAsync(ct);
                return Ok(ApiResponse<object>.Ok(new
                {
                    enabled = _opt.Enabled,
                    enforceAllApi = _opt.EnforceAllApi,
                    needsBootstrap = _opt.Enabled && !hasUsers,
                    hasUsers,
                    dbReady = true
                }));
            }
            catch
            {
                // 表未建时不要拖垮前端；提示执行 SQL
                return Ok(ApiResponse<object>.Ok(new
                {
                    enabled = _opt.Enabled,
                    enforceAllApi = _opt.EnforceAllApi,
                    needsBootstrap = false,
                    hasUsers = false,
                    dbReady = false,
                    message = "请先执行 SQL/20261105_admin_users.sql"
                }));
            }
        }

        [HttpGet("page-keys")]
        public IActionResult PageKeys()
        {
            string TopLabel(string k) => k switch
            {
                AdminPageKeys.Monitor => "实时监控",
                AdminPageKeys.BigScreen => "数据大屏",
                AdminPageKeys.Traceability => "产品追溯",
                AdminPageKeys.Alarm => "报警管理",
                AdminPageKeys.Product => "产品管理",
                AdminPageKeys.WorkOrder => "工单管理",
                AdminPageKeys.Write => "写入调试",
                AdminPageKeys.Config => "配置管理",
                AdminPageKeys.Health => "系统健康",
                _ => k
            };

            var topLevel = AdminPageKeys.TopLevelAssignable.Select(k => new
            {
                key = k,
                label = TopLabel(k),
                tab = (string?)null,
                group = "top",
                parent = (string?)null
            }).ToList();
            var configTabs = AdminPageKeys.ConfigTabs.Select(t => new
            {
                key = t.Key,
                label = t.Label,
                tab = (string?)t.Tab,
                group = "config",
                parent = (string?)AdminPageKeys.Config
            }).ToList();
            return Ok(ApiResponse<object>.Ok(new
            {
                items = topLevel.Concat(configTabs).ToList(),
                topLevel,
                configTabs
            }));
        }

        [HttpPost("bootstrap")]
        public async Task<IActionResult> Bootstrap([FromBody] BootstrapRequest req, CancellationToken ct)
        {
            if (!_opt.Enabled)
                return BadRequest(ApiResponse.Fail("AdminAuth 未启用", ErrorCodes.InvalidParameter));
            try
            {
                var user = await _auth.BootstrapSuperAdminAsync(req.Username, req.Password, req.DisplayName, ct);
                var token = _auth.CreateToken(user);
                return Ok(ApiResponse<object>.Ok(MapLogin(user, token), "超管已创建"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginRequest req, CancellationToken ct)
        {
            if (!_opt.Enabled)
                return BadRequest(ApiResponse.Fail("AdminAuth 未启用", ErrorCodes.InvalidParameter));
            var result = await _auth.LoginAsync(req.Username ?? "", req.Password ?? "", ct);
            if (result == null)
                return Unauthorized(ApiResponse.Fail("用户名或密码错误", ErrorCodes.InvalidParameter));
            var (user, token) = result.Value;
            return Ok(ApiResponse<object>.Ok(MapLogin(user, token), "登录成功"));
        }

        [HttpGet("me")]
        public async Task<IActionResult> Me(CancellationToken ct)
        {
            if (!_opt.Enabled)
                return Ok(ApiResponse<object>.Ok(new { enabled = false }));

            // /api/auth 为匿名前缀，需自行解析 Bearer
            var header = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return Unauthorized(ApiResponse.Fail("未登录", ErrorCodes.InvalidParameter));

            var token = header["Bearer ".Length..].Trim();
            try
            {
                var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
                var key = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
                    System.Text.Encoding.UTF8.GetBytes(PadSecret(_opt.JwtSecret)));
                var principal = handler.ValidateToken(token, new Microsoft.IdentityModel.Tokens.TokenValidationParameters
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
                var uidStr = principal.FindFirst("uid")?.Value;
                if (string.IsNullOrEmpty(uidStr) || !long.TryParse(uidStr, out var uid))
                    return Unauthorized(ApiResponse.Fail("未登录或登录已过期", ErrorCodes.InvalidParameter));

                var user = await _auth.GetByIdAsync(uid, ct);
                if (user == null || !user.Enable)
                    return Unauthorized(ApiResponse.Fail("用户不存在或已禁用", ErrorCodes.InvalidParameter));

                return Ok(ApiResponse<object>.Ok(MapUser(user)));
            }
            catch
            {
                return Unauthorized(ApiResponse.Fail("未登录或登录已过期", ErrorCodes.InvalidParameter));
            }
        }

        private static string PadSecret(string? secret)
        {
            var s = string.IsNullOrWhiteSpace(secret)
                ? "FanucDataCollector-AdminAuth-ChangeMe-32chars!"
                : secret;
            return s.Length < 32 ? s.PadRight(32, '0') : s;
        }

        private static object MapLogin(Data.Entities.AdminUser user, string token) => new
        {
            token,
            user = MapUser(user)
        };

        private static object MapUser(Data.Entities.AdminUser user) => new
        {
            user.Id,
            user.Username,
            user.DisplayName,
            user.IsSuperAdmin,
            user.Enable,
            allowedPages = user.IsSuperAdmin
                ? AdminPageKeys.TopLevelAssignable
                    .Concat(AdminPageKeys.AllConfigTabKeys)
                    .Concat(new[] { AdminPageKeys.Users })
                    .ToList()
                : AdminAuthService.ParsePages(user.AllowedPagesJson)
        };
    }

    public class BootstrapRequest
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
    }

    public class LoginRequest
    {
        public string? Username { get; set; }
        public string? Password { get; set; }
    }
}
