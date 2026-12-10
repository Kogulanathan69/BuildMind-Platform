using System.Security.Claims;
using BuildMind.API.Security;
using BuildMind.Application.Features.Auth.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.Identity;

public sealed class MustChangePasswordMiddlewareTests
{
    [Fact]
    public async Task Blocks_protected_routes_with_403_until_password_changed_and_allows_exempt_routes()
    {
        var userId = Guid.NewGuid();
        var reader = new StubSecurityStateReader(new UserSecurityState(true, 1, null, MustChangePassword: true));
        var services = new ServiceCollection().AddSingleton<IUserSecurityStateReader>(reader).BuildServiceProvider();

        var blocked = await InvokeAsync(services, userId, HttpMethods.Get, "/api/v1/projects");
        Assert.Equal(StatusCodes.Status403Forbidden, blocked.Response.StatusCode);

        var allowChangePassword = await InvokeAsync(services, userId, HttpMethods.Post, "/api/v1/users/me/password");
        Assert.Equal(StatusCodes.Status200OK, allowChangePassword.Response.StatusCode);

        var allowLogout = await InvokeAsync(services, userId, HttpMethods.Post, "/api/v1/auth/logout");
        Assert.Equal(StatusCodes.Status200OK, allowLogout.Response.StatusCode);

        reader.State = new UserSecurityState(true, 2, null, MustChangePassword: false);
        var unblocked = await InvokeAsync(services, userId, HttpMethods.Get, "/api/v1/projects");
        Assert.Equal(StatusCodes.Status200OK, unblocked.Response.StatusCode);
    }

    private static async Task<DefaultHttpContext> InvokeAsync(IServiceProvider services, Guid userId, string method, string path)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", userId.ToString("D")),
                new Claim("tv", "1")
            ], "Bearer")),
        };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();

        var middleware = new MustChangePasswordMiddleware(ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context);
        return context;
    }

    private sealed class StubSecurityStateReader(UserSecurityState? initial) : IUserSecurityStateReader
    {
        public UserSecurityState? State { get; set; } = initial;
        public Task<UserSecurityState?> GetAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(State);
    }
}
