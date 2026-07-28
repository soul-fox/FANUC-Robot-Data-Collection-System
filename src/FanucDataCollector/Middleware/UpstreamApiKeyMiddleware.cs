using FanucDataCollector.Options;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace FanucDataCollector.Middleware
{
    /// <summary>
    /// 保护 /api/upstream/* ：配置了 Upstream:ApiKey 时要求请求头 X-Api-Key 匹配。
    /// 未配置密钥时放行（本地开发）。
    /// </summary>
    public class UpstreamApiKeyMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly UpstreamOptions _options;
        private readonly ILogger<UpstreamApiKeyMiddleware> _logger;

        public UpstreamApiKeyMiddleware(
            RequestDelegate next,
            IOptions<UpstreamOptions> options,
            ILogger<UpstreamApiKeyMiddleware> logger)
        {
            _next = next;
            _options = options.Value;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value ?? string.Empty;
            if (!path.StartsWith("/api/upstream", StringComparison.OrdinalIgnoreCase))
            {
                await _next(context);
                return;
            }

            var expected = _options.ApiKey?.Trim();
            if (string.IsNullOrEmpty(expected))
            {
                await _next(context);
                return;
            }

            if (!TryGetProvidedKey(context.Request, out var provided) ||
                !string.Equals(provided, expected, StringComparison.Ordinal))
            {
                _logger.LogWarning("上游 API Key 校验失败 Path={Path}", path);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    success = false,
                    message = "未授权：缺少或错误的 X-Api-Key",
                    errorCode = "UPSTREAM_UNAUTHORIZED"
                }));
                return;
            }

            await _next(context);
        }

        private static bool TryGetProvidedKey(HttpRequest request, out string key)
        {
            key = string.Empty;
            if (request.Headers.TryGetValue("X-Api-Key", out var header) &&
                !string.IsNullOrWhiteSpace(header))
            {
                key = header.ToString().Trim();
                return true;
            }

            var auth = request.Headers.Authorization.ToString();
            if (!string.IsNullOrWhiteSpace(auth) &&
                auth.StartsWith("ApiKey ", StringComparison.OrdinalIgnoreCase))
            {
                key = auth["ApiKey ".Length..].Trim();
                return !string.IsNullOrEmpty(key);
            }

            return false;
        }
    }
}
