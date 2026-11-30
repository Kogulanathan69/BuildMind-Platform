using System.Security.Claims;
using System.Text.Json;
using BuildMind.API.Endpoints.Administration;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Administration;
using BuildMind.Application.Features.Auth.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.Identity;

/// <summary>GET /api/v1/users/me/access: routing view for the single shared login page.</summary>
public sealed class CurrentUserAccessTests
{
    private static readonly Guid UserId = Guid.Parse("8f3a3c4e-1d2b-4c5d-9e6f-0a1b2c3d4e5f");

    private static PrincipalContext Principal(bool active, string[] roles, string[] modules) =>
        new(UserId, active, new HashSet<string>(roles, StringComparer.Ordinal), new HashSet<string>(modules, StringComparer.Ordinal));

    [Fact]
    public void Customer_without_roles_lands_on_customer_area_with_no_modules()
    {
        var access = AccessProfile.Build(UserId, Principal(true, [], []), new UserSecurityState(true, 1));

        Assert.Equal(AccessHomeAreas.Customer, access.HomeArea);
        Assert.Empty(access.Roles.ToArray());
        Assert.Empty(access.Modules.ToArray());
        Assert.False(access.MustChangePassword);
    }

    [Fact]
    public void Unknown_user_is_treated_as_customer()
    {
        var access = AccessProfile.Build(UserId, null, null);

        Assert.Equal(AccessHomeAreas.Customer, access.HomeArea);
        Assert.Empty(access.Roles.ToArray());
        Assert.Empty(access.Modules.ToArray());
    }

    [Fact]
    public void Admin_sees_every_module_and_wins_over_other_roles()
    {
        var access = AccessProfile.Build(
            UserId,
            Principal(true, [PrincipalRoles.Architect, PrincipalRoles.Admin], []),
            new UserSecurityState(true, 1));

        Assert.Equal(AccessHomeAreas.Admin, access.HomeArea);
        Assert.Equal(new[] { PrincipalRoles.Admin, PrincipalRoles.Architect }, access.Roles.ToArray());
        Assert.Equal(AdminModules.All.Order(StringComparer.Ordinal).ToArray(), access.Modules.ToArray());
    }

    [Fact]
    public void Staff_sees_only_assigned_known_modules_sorted()
    {
        var access = AccessProfile.Build(
            UserId,
            Principal(true, [PrincipalRoles.Staff], [AdminModules.Reports, "NOT_A_MODULE", AdminModules.Customers]),
            new UserSecurityState(true, 1));

        Assert.Equal(AccessHomeAreas.Staff, access.HomeArea);
        Assert.Equal(new[] { PrincipalRoles.Staff }, access.Roles.ToArray());
        Assert.Equal(new[] { AdminModules.Customers, AdminModules.Reports }, access.Modules.ToArray());
    }

    [Fact]
    public void Architect_lands_on_architect_area_without_admin_modules()
    {
        var access = AccessProfile.Build(UserId, Principal(true, [PrincipalRoles.Architect], []), null);

        Assert.Equal(AccessHomeAreas.Architect, access.HomeArea);
        Assert.Equal(new[] { PrincipalRoles.Architect }, access.Roles.ToArray());
        Assert.Empty(access.Modules.ToArray());
    }

    [Fact]
    public void Inactive_account_gets_no_roles_or_modules()
    {
        var access = AccessProfile.Build(
            UserId,
            Principal(false, [PrincipalRoles.Admin], [AdminModules.Projects]),
            new UserSecurityState(false, 1));

        Assert.Equal(AccessHomeAreas.Customer, access.HomeArea);
        Assert.Empty(access.Roles.ToArray());
        Assert.Empty(access.Modules.ToArray());
    }

    [Fact]
    public void Temporary_password_state_is_reported()
    {
        var access = AccessProfile.Build(
            UserId,
            Principal(true, [PrincipalRoles.Staff], [AdminModules.Projects]),
            new UserSecurityState(true, 1, MustChangePassword: true));

        Assert.True(access.MustChangePassword);
        Assert.Equal(AccessHomeAreas.Staff, access.HomeArea);
    }

    [Fact]
    public async Task Endpoint_returns_fresh_access_as_camel_case_json_with_no_store()
    {
        var directory = new StubDirectory(Principal(true, [PrincipalRoles.Staff], [AdminModules.Projects]));
        var reader = new StubSecurityStateReader(new UserSecurityState(true, 1, MustChangePassword: true));
        var context = NewContext(reader);

        var result = await AccountSecurityEndpointModule.GetAccessAsync(
            context, new StubCurrentUser(UserId), directory, CancellationToken.None);
        await result.ExecuteAsync(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(1, directory.Calls);

        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        var root = json.RootElement;
        Assert.Equal(UserId, root.GetProperty("userId").GetGuid());
        Assert.Equal("STAFF", root.GetProperty("homeArea").GetString());
        Assert.True(root.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("STAFF", Assert.Single(root.GetProperty("roles").EnumerateArray()).GetString());
        Assert.Equal("PROJECTS", Assert.Single(root.GetProperty("modules").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Endpoint_without_authenticated_user_returns_401_and_reads_nothing()
    {
        var directory = new StubDirectory(null);
        var context = NewContext(null);

        var result = await AccountSecurityEndpointModule.GetAccessAsync(
            context, new StubCurrentUser(null), directory, CancellationToken.None);

        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, status.StatusCode);
        Assert.Equal(0, directory.Calls);
    }

    [Fact]
    public async Task Access_route_stays_reachable_while_a_password_change_is_pending()
    {
        var reader = new StubSecurityStateReader(new UserSecurityState(true, 1, MustChangePassword: true));
        var services = new ServiceCollection().AddSingleton<IUserSecurityStateReader>(reader).BuildServiceProvider();

        var access = await InvokeMiddlewareAsync(services, HttpMethods.Get, "/api/v1/users/me/access");
        Assert.Equal(StatusCodes.Status200OK, access.Response.StatusCode);

        var otherWrite = await InvokeMiddlewareAsync(services, HttpMethods.Post, "/api/v1/users/me/access");
        Assert.Equal(StatusCodes.Status403Forbidden, otherWrite.Response.StatusCode);
    }

    [Fact]
    public async Task Security_status_route_uses_the_real_path_while_a_password_change_is_pending()
    {
        var reader = new StubSecurityStateReader(new UserSecurityState(true, 1, MustChangePassword: true));
        var services = new ServiceCollection().AddSingleton<IUserSecurityStateReader>(reader).BuildServiceProvider();

        var security = await InvokeMiddlewareAsync(services, HttpMethods.Get, "/api/v1/users/me/security");
        Assert.Equal(StatusCodes.Status200OK, security.Response.StatusCode);

        var staleName = await InvokeMiddlewareAsync(services, HttpMethods.Get, "/api/v1/users/me/security-status");
        Assert.Equal(StatusCodes.Status403Forbidden, staleName.Response.StatusCode);

        var events = await InvokeMiddlewareAsync(services, HttpMethods.Get, "/api/v1/users/me/security-events");
        Assert.Equal(StatusCodes.Status403Forbidden, events.Response.StatusCode);
    }

    private static DefaultHttpContext NewContext(IUserSecurityStateReader? reader)
    {
        var services = new ServiceCollection().AddLogging();
        if (reader is not null) services.AddSingleton(reader);
        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            Response = { Body = new MemoryStream() },
        };
    }

    private static async Task<DefaultHttpContext> InvokeMiddlewareAsync(IServiceProvider services, string method, string path)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", UserId.ToString("D")),
                new Claim("tv", "1"),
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

    private sealed class StubDirectory(PrincipalContext? principal) : IPrincipalDirectory
    {
        public int Calls { get; private set; }

        public Task<PrincipalContext?> GetAsync(Guid userId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(principal);
        }
    }

    private sealed class StubSecurityStateReader(UserSecurityState? state) : IUserSecurityStateReader
    {
        public Task<UserSecurityState?> GetAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(state);
    }

    private sealed class StubCurrentUser(Guid? userId) : ICurrentUser
    {
        public bool IsAuthenticated => userId is not null;
        public Guid? UserId => userId;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>(StringComparer.Ordinal);
        public Guid GetRequiredUserId() => userId ?? throw new UnauthenticatedAccessException();
    }
}
