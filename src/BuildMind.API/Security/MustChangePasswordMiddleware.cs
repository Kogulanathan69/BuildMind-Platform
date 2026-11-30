using System.Text.Json;
using BuildMind.API.Errors;
using BuildMind.Application.Features.Auth.Abstractions;

namespace BuildMind.API.Security;

/// <summary>
/// Enforces temporary-password rotation: any authenticated caller whose account has <c>MustChangePassword == true</c>
/// receives <c>403 PASSWORD_CHANGE_REQUIRED</c> on protected endpoints until they rotate their password via
/// <c>POST /api/v1/users/me/password</c> or log out.
/// </summary>
internal sealed class MustChangePasswordMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var principal = context.User;
        if (principal.Identity?.IsAuthenticated == true
            && context.RequestServices?.GetService(typeof(IUserSecurityStateReader)) is IUserSecurityStateReader reader
            && !IsAllowedWhenRotationRequired(context.Request.Method, context.Request.Path.Value)
            && ActiveSessionMiddleware.TryReadSession(principal, out var userId, out _))
        {
            var state = await reader.GetAsync(userId, context.RequestAborted).ConfigureAwait(false);
            if (state?.MustChangePassword == true)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.Headers.CacheControl = "no-store";
                context.Response.ContentType = "application/problem+json";
                const string code = "PASSWORD_CHANGE_REQUIRED";
                var payload = new
                {
                    type = ProblemDetailsDefaults.GetTypeForCode(code),
                    title = "Password change required.",
                    status = 403,
                    detail = "A temporary password must be changed before accessing this resource.",
                    code,
                    traceId = context.TraceIdentifier
                };
                await context.Response.WriteAsync(JsonSerializer.Serialize(payload), context.RequestAborted).ConfigureAwait(false);
                return;
            }
        }

        await next(context).ConfigureAwait(false);
    }

    private static bool IsAllowedWhenRotationRequired(string method, string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var p = path.TrimEnd('/');
        if (HttpMethods.IsPost(method))
        {
            return string.Equals(p, "/api/v1/users/me/password", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/api/v1/auth/logout", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/api/v1/auth/logout-all", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase);
        }

        if (HttpMethods.IsGet(method))
        {
            return string.Equals(p, "/api/v1/users/me", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/api/v1/users/me/access", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/api/v1/users/me/security-status", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/api/v1/profile", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/health", StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, "/health/ready", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
