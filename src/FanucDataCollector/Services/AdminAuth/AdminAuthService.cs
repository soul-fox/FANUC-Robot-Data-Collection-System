using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FanucDataCollector.Services.AdminAuth
{
    public class AdminAuthService : IAdminAuthService
    {
        private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly AdminAuthOptions _opt;

        public AdminAuthService(IServiceScopeFactory scopeFactory, IOptions<AdminAuthOptions> opt)
        {
            _scopeFactory = scopeFactory;
            _opt = opt.Value;
        }

        public async Task<bool> HasAnyUserAsync(CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.AdminUsers.AsNoTracking().AnyAsync(ct);
        }

        public async Task<AdminUser?> FindByUsernameAsync(string username, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var u = username.Trim();
            return await db.AdminUsers.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Username == u, ct);
        }

        public async Task<AdminUser?> GetByIdAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.AdminUsers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        }

        public async Task<AdminUser> BootstrapSuperAdminAsync(
            string username, string password, string? displayName, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(username) || username.Trim().Length < 3)
                throw new ArgumentException("用户名至少 3 位");
            if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
                throw new ArgumentException("密码至少 6 位");

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            if (await db.AdminUsers.AnyAsync(ct))
                throw new InvalidOperationException("已存在用户，不能重复初始化超管");

            var entity = new AdminUser
            {
                Username = username.Trim(),
                PasswordHash = HashPassword(password),
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? "超级管理员" : displayName.Trim(),
                IsSuperAdmin = true,
                Enable = true,
                AllowedPagesJson = null,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.AdminUsers.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<(AdminUser user, string token)?> LoginAsync(
            string username, string password, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var u = username.Trim();
            var user = await db.AdminUsers.FirstOrDefaultAsync(x => x.Username == u, ct);
            if (user == null || !user.Enable) return null;
            if (!VerifyPassword(password, user.PasswordHash)) return null;
            return (user, CreateToken(user));
        }

        public string CreateToken(AdminUser user)
        {
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(EnsureSecret(_opt.JwtSecret)));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var pages = user.IsSuperAdmin
                ? AdminPageKeys.TopLevelAssignable
                    .Concat(AdminPageKeys.AllConfigTabKeys)
                    .Concat(new[] { AdminPageKeys.Users })
                    .Distinct()
                    .ToArray()
                : ParsePages(user.AllowedPagesJson).ToArray();

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new(JwtRegisteredClaimNames.UniqueName, user.Username),
                new("uid", user.Id.ToString()),
                new("username", user.Username),
                new("isSuperAdmin", user.IsSuperAdmin ? "1" : "0"),
                new("pages", JsonSerializer.Serialize(pages))
            };
            if (!string.IsNullOrWhiteSpace(user.DisplayName))
                claims.Add(new Claim("displayName", user.DisplayName));

            var hours = Math.Clamp(_opt.TokenExpireHours, 1, 168);
            var token = new JwtSecurityToken(
                issuer: _opt.JwtIssuer,
                audience: _opt.JwtAudience,
                claims: claims,
                expires: DateTime.UtcNow.AddHours(hours),
                signingCredentials: creds);
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public async Task<List<AdminUser>> ListUsersAsync(CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            return await db.AdminUsers.AsNoTracking().OrderByDescending(x => x.IsSuperAdmin).ThenBy(x => x.Id).ToListAsync(ct);
        }

        public async Task<AdminUser> CreateOperatorAsync(UpsertOperatorRequest req, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(req.Username) || req.Username.Trim().Length < 3)
                throw new ArgumentException("用户名至少 3 位");
            if (string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 6)
                throw new ArgumentException("密码至少 6 位");

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var name = req.Username.Trim();
            if (await db.AdminUsers.AnyAsync(x => x.Username == name, ct))
                throw new ArgumentException("用户名已存在");

            var entity = new AdminUser
            {
                Username = name,
                PasswordHash = HashPassword(req.Password),
                DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? name : req.DisplayName.Trim(),
                IsSuperAdmin = false,
                Enable = req.Enable,
                AllowedPagesJson = SerializePages(req.AllowedPages),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.AdminUsers.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task<AdminUser> UpdateOperatorAsync(long id, UpsertOperatorRequest req, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.AdminUsers.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("用户不存在");
            if (entity.IsSuperAdmin)
                throw new InvalidOperationException("不能通过此接口修改超管（可改自己的密码请用改密接口）");

            if (!string.IsNullOrWhiteSpace(req.Username))
            {
                var name = req.Username.Trim();
                if (name != entity.Username && await db.AdminUsers.AnyAsync(x => x.Username == name, ct))
                    throw new ArgumentException("用户名已存在");
                entity.Username = name;
            }
            if (!string.IsNullOrWhiteSpace(req.DisplayName))
                entity.DisplayName = req.DisplayName.Trim();
            entity.Enable = req.Enable;
            entity.AllowedPagesJson = SerializePages(req.AllowedPages);
            if (!string.IsNullOrWhiteSpace(req.Password))
            {
                if (req.Password.Length < 6) throw new ArgumentException("密码至少 6 位");
                entity.PasswordHash = HashPassword(req.Password);
            }
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return entity;
        }

        public async Task DeleteOperatorAsync(long id, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.AdminUsers.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("用户不存在");
            if (entity.IsSuperAdmin)
                throw new InvalidOperationException("不能删除超管");
            db.AdminUsers.Remove(entity);
            await db.SaveChangesAsync(ct);
        }

        public async Task ChangePasswordAsync(long id, string newPassword, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
                throw new ArgumentException("密码至少 6 位");
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();
            var entity = await db.AdminUsers.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ArgumentException("用户不存在");
            entity.PasswordHash = HashPassword(newPassword);
            entity.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        public static List<string> ParsePages(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(json, JsonOpts) ?? new List<string>();
                var normalized = list
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim())
                    .Where(AdminPageKeys.IsKnown)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                // 勾了任一配置二级时，自动带上一级 config，便于菜单显示
                if (normalized.Any(p => p.StartsWith("config.", StringComparison.OrdinalIgnoreCase))
                    && !normalized.Contains(AdminPageKeys.Config, StringComparer.OrdinalIgnoreCase))
                {
                    normalized.Add(AdminPageKeys.Config);
                }
                return normalized;
            }
            catch
            {
                return new List<string>();
            }
        }

        private static string SerializePages(IEnumerable<string>? pages)
        {
            var list = (pages ?? Array.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Where(AdminPageKeys.IsKnown)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (list.Any(p => p.StartsWith("config.", StringComparison.OrdinalIgnoreCase))
                && !list.Contains(AdminPageKeys.Config, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(AdminPageKeys.Config);
            }
            return JsonSerializer.Serialize(list, JsonOpts);
        }

        private static string EnsureSecret(string? secret)
        {
            var s = string.IsNullOrWhiteSpace(secret)
                ? "FanucDataCollector-AdminAuth-ChangeMe-32chars!"
                : secret;
            if (s.Length < 32) s = s.PadRight(32, '0');
            return s;
        }

        /// <summary>PBKDF2 格式：pbkdf2$iterations$saltBase64$hashBase64</summary>
        public static string HashPassword(string password)
        {
            const int iterations = 100_000;
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                32);
            return $"pbkdf2${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        public static bool VerifyPassword(string password, string stored)
        {
            try
            {
                var parts = stored.Split('$');
                if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
                var iterations = int.Parse(parts[1]);
                var salt = Convert.FromBase64String(parts[2]);
                var expect = Convert.FromBase64String(parts[3]);
                var actual = Rfc2898DeriveBytes.Pbkdf2(
                    Encoding.UTF8.GetBytes(password),
                    salt,
                    iterations,
                    HashAlgorithmName.SHA256,
                    expect.Length);
                return CryptographicOperations.FixedTimeEquals(actual, expect);
            }
            catch
            {
                return false;
            }
        }
    }
}
