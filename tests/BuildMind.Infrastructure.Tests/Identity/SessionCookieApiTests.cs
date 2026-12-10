using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildMind.Infrastructure.Tests.Support;
using Xunit;
using static BuildMind.Infrastructure.Tests.Identity.M1ApiIntegrationTests;

namespace BuildMind.Infrastructure.Tests.Identity;

/// <summary>Browser sessions: the refresh token travels only in an HttpOnly cookie, never in a body scripts can read.</summary>
public sealed class SessionCookieApiTests
{
    private const string Email = "dana@example.invalid";
    private const string Origin = "http://localhost:4200";

    [Fact]
    public async Task Cookie_login_keeps_the_refresh_token_out_of_the_body_and_refresh_rotates_it()
    {
        var store = new InMemoryM1Store();
        await using var factory = Factory(store);
        using var client = factory.CreateClient();
        using var login = await SignInAsync(client);

        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("bm_refresh=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"refreshToken\"", await login.Content.ReadAsStringAsync());

        using var refresh = await client.SendAsync(Session("/api/v1/auth/refresh"));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.DoesNotContain("\"refreshToken\"", await refresh.Content.ReadAsStringAsync());
        Assert.NotEqual(cookie, Assert.Single(refresh.Headers.GetValues("Set-Cookie")));
        Assert.Equal(2, store.RefreshTokens.Count);
    }

    [Fact]
    public async Task The_cookie_alone_cannot_refresh_without_the_session_header()
    {
        var store = new InMemoryM1Store();
        await using var factory = Factory(store);
        using var client = factory.CreateClient();
        using var login = await SignInAsync(client);

        using var forged = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = "" });

        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        Assert.Single(store.RefreshTokens);
    }

    [Fact]
    public async Task Sign_out_revokes_the_session_and_removes_the_cookie()
    {
        var store = new InMemoryM1Store();
        await using var factory = Factory(store);
        using var client = factory.CreateClient();
        using var login = await SignInAsync(client);
        var access = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];

        using var logout = Session("/api/v1/auth/logout");
        logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var done = await client.SendAsync(logout);

        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
        Assert.Contains("expires=Thu, 01 Jan 1970", Assert.Single(done.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
        using var replayClient = factory.CreateClient();
        using var replay = Session("/api/v1/auth/refresh");
        replay.Headers.Add("Cookie", cookie);
        using var rejected = await replayClient.SendAsync(replay);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Contains("bm_refresh=;", Assert.Single(rejected.Headers.GetValues("Set-Cookie")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Credentialed_cors_is_granted_to_the_session_endpoints_only()
    {
        var store = new InMemoryM1Store();
        await using var factory = Factory(store);
        using var client = factory.CreateClient();

        using var refresh = await client.SendAsync(Preflight("/api/v1/auth/refresh"));
        using var other = await client.SendAsync(Preflight("/api/v1/users/me"));

        Assert.Equal("true", Assert.Single(refresh.Headers.GetValues("Access-Control-Allow-Credentials")));
        Assert.Equal(Origin, Assert.Single(refresh.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.False(other.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    private static HttpRequestMessage Preflight(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, path);
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Access-Control-Request-Method", path.EndsWith("me", StringComparison.Ordinal) ? "GET" : "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        return request;
    }

    private static HttpRequestMessage Session(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { refreshToken = "" }) };
        request.Headers.Add("X-BuildMind-Session", "cookie");
        return request;
    }

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient client)
    {
        using var registration = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = Email, password = Password });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = Email, password = Password }),
        };
        request.Headers.Add("X-BuildMind-Session", "cookie");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory(InMemoryM1Store store) =>
        CreateFactory(store, s =>
        {
            s["Authentication:RefreshTokens:Enabled"] = "true";
            s["Cors:AllowedOrigins:0"] = Origin;
        });
}
