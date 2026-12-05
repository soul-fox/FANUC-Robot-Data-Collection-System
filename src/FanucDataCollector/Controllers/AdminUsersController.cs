using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.AdminAuth;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/admin/users")]
    [Produces("application/json")]
    public class AdminUsersController : ControllerBase
    {
        private readonly IAdminAuthService _auth;

        public AdminUsersController(IAdminAuthService auth)
        {
            _auth = auth;
        }

        [HttpGet]
        public async Task<IActionResult> List(CancellationToken ct)
        {
            var list = await _auth.ListUsersAsync(ct);
            return Ok(ApiResponse<object>.Ok(list.Select(MapUser)));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] UpsertOperatorRequest req, CancellationToken ct)
        {
            try
            {
                var u = await _auth.CreateOperatorAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(MapUser(u), "已创建"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpsertOperatorRequest req, CancellationToken ct)
        {
            try
            {
                var u = await _auth.UpdateOperatorAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(MapUser(u), "已更新"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            try
            {
                await _auth.DeleteOperatorAsync(id, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}/password")]
        public async Task<IActionResult> ChangePassword(long id, [FromBody] ChangePasswordRequest req, CancellationToken ct)
        {
            try
            {
                // 超管可改任何人；使用用户仅可改自己（中间件已要求登录；此处再校验）
                var selfId = User.FindFirst("uid")?.Value;
                var isSuper = User.FindFirst("isSuperAdmin")?.Value == "1";
                if (!isSuper && selfId != id.ToString())
                    return StatusCode(403, ApiResponse.Fail("无权修改他人密码", ErrorCodes.InvalidParameter));

                await _auth.ChangePasswordAsync(id, req.Password ?? "", ct);
                return Ok(ApiResponse.Ok("密码已更新"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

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
                : AdminAuthService.ParsePages(user.AllowedPagesJson),
            user.CreatedAt,
            user.UpdatedAt
        };
    }

    public class ChangePasswordRequest
    {
        public string? Password { get; set; }
    }
}
