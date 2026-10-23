using System.Linq;
using FanucDataCollector.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.Files
{
    public interface IFileStorageService
    {
        FileStorageOptions Options { get; }
        string ResolveRootPath();
        Task<FileUploadResult> SaveAsync(IFormFile file, string? subPath, CancellationToken ct = default);
    }

    public class FileUploadResult
    {
        public string Url { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long Size { get; set; }
    }

    public class FileStorageService : IFileStorageService
    {
        private readonly FileStorageOptions _options;
        private readonly IHostEnvironment _env;

        public FileStorageService(IOptions<FileStorageOptions> options, IHostEnvironment env)
        {
            _options = options.Value;
            _env = env;
        }

        public FileStorageOptions Options => _options;

        public string ResolveRootPath()
        {
            var configured = (_options.RootPath ?? "App_Data/media").Trim();
            if (Path.IsPathRooted(configured)) return Path.GetFullPath(configured);
            return Path.GetFullPath(Path.Combine(_env.ContentRootPath, configured));
        }

        public async Task<FileUploadResult> SaveAsync(IFormFile file, string? subPath, CancellationToken ct = default)
        {
            if (file == null || file.Length <= 0)
                throw new ArgumentException("未选择文件");

            var maxBytes = Math.Max(1, _options.MaxSizeMb) * 1024L * 1024L;
            if (file.Length > maxBytes)
                throw new ArgumentException($"文件过大，最大 {_options.MaxSizeMb}MB");

            var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
            var allowed = _options.AllowedExtensions ?? Array.Empty<string>();
            if (allowed.Length > 0 && !allowed.Contains(ext))
            {
                var shown = string.IsNullOrEmpty(ext) ? "(无扩展名)" : ext;
                throw new ArgumentException($"不支持的文件类型：{shown}");
            }

            var root = ResolveRootPath();
            var safeSub = SanitizeSubPath(subPath);
            var day = DateTime.UtcNow.ToString("yyyyMMdd");
            var dir = string.IsNullOrEmpty(safeSub)
                ? Path.Combine(root, day)
                : Path.Combine(root, safeSub, day);
            Directory.CreateDirectory(dir);

            var name = $"{DateTime.UtcNow:HHmmss}_{Guid.NewGuid():N}{ext}";
            var full = Path.Combine(dir, name);
            await using (var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.CopyToAsync(stream, ct);
            }

            var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
            var req = (_options.RequestPath ?? "/media").TrimEnd('/');
            if (string.IsNullOrWhiteSpace(req)) req = "/media";
            if (!req.StartsWith('/')) req = "/" + req;

            return new FileUploadResult
            {
                Url = $"{req}/{rel}",
                RelativePath = rel,
                FileName = name,
                Size = file.Length
            };
        }

        private static string SanitizeSubPath(string? subPath)
        {
            if (string.IsNullOrWhiteSpace(subPath)) return "inspection";
            var parts = subPath
                .Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p != "." && p != ".." && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToArray();
            return parts.Length == 0 ? "inspection" : string.Join(Path.DirectorySeparatorChar, parts);
        }
    }
}
