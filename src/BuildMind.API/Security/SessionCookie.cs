using System.Net;
using BuildMind.Application.Features.Auth.DTOs;

namespace BuildMind.API.Security;

/// <summary>
/// Refresh-token transport for the browser application: an HttpOnly, SameSite=Strict cookie sent only to the
/// authentication endpoints, so a page reload can restore the session and scripts never hold the refresh token.
/// </summary>
/// <remarks>
/// Used only when the request carries <c>X-BuildMind-Session: cookie</c>. A custom header cannot be added to a
/// cross-site request without a CORS preflight, so a forged form or link cannot use the cookie. Other clients keep
/// the request/response body contract unchanged. Rotation, replay detection and revocation are not affected.
/// </remarks>
public static class SessionCookie
{
    public const string Header = "X-BuildMind-Session";
    public const string Name = "bm_refresh";
    private const string Path = "/api/v1/auth";

    public static bool Requested(HttpContext context) =>
        string.Equals(context.Request.Headers[Header], "cookie", StringComparison.Ordinal);

    /// <summary>The token to use: the cookie for a browser session, otherwise the one in the request body.</summary>
    public static string? Read(HttpContext context, string? bodyToken) =>
        Requested(context) ? context.Request.Cookies[Name] : bodyToken;

    /// <summary>For a browser session, moves the refresh token from the response body into the cookie.</summary>
    public static AuthResponse Issue(HttpContext context, AuthResponse response)
    {
        if (!Requested(context) || response.RefreshToken is null)
            return response;

        var options = Options(context);
        options.Expires = response.RefreshTokenExpiresAtUtc;
        context.Response.Cookies.Append(Name, response.RefreshToken, options);
        return new AuthResponse
        {
            AccessToken = response.AccessToken,
            TokenType = response.TokenType,
            ExpiresAtUtc = response.ExpiresAtUtc,
            User = response.User,
            RefreshTokenExpiresAtUtc = response.RefreshTokenExpiresAtUtc,
        };
    }

    public static void Clear(HttpContext context)
    {
        if (Requested(context))
            context.Response.Cookies.Delete(Name, Options(context));
    }

    // Secure everywhere except plain-HTTP loopback development, where there is no TLS to require.
    private static CookieOptions Options(HttpContext context) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Path = Path,
        Secure = context.Request.IsHttps || !IsLoopback(context.Request.Host.Host),
        IsEssential = true,
    };

    private static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
}
