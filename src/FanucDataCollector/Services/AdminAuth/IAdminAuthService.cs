using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Services.AdminAuth
{
    public interface IAdminAuthService
    {
        Task<bool> HasAnyUserAsync(CancellationToken ct = default);
        Task<AdminUser?> FindByUsernameAsync(string username, CancellationToken ct = default);
        Task<AdminUser?> GetByIdAsync(long id, CancellationToken ct = default);
        Task<AdminUser> BootstrapSuperAdminAsync(string username, string password, string? displayName, CancellationToken ct = default);
        Task<(AdminUser user, string token)?> LoginAsync(string username, string password, CancellationToken ct = default);
        string CreateToken(AdminUser user);
        Task<List<AdminUser>> ListUsersAsync(CancellationToken ct = default);
        Task<AdminUser> CreateOperatorAsync(UpsertOperatorRequest req, CancellationToken ct = default);
        Task<AdminUser> UpdateOperatorAsync(long id, UpsertOperatorRequest req, CancellationToken ct = default);
        Task DeleteOperatorAsync(long id, CancellationToken ct = default);
        Task ChangePasswordAsync(long id, string newPassword, CancellationToken ct = default);
    }

    public class UpsertOperatorRequest
    {
        public string Username { get; set; } = string.Empty;
        public string? Password { get; set; }
        public string? DisplayName { get; set; }
        public bool Enable { get; set; } = true;
        public List<string> AllowedPages { get; set; } = new();
    }
}
