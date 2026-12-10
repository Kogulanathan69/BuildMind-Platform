using BuildMind.API.Endpoints.Administration;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Administration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BuildMind.Infrastructure.Tests.Operator;

/// <summary>The privilege gate every /admin route uses: only a fresh, active ADMIN principal passes; customers, staff and architects do not.</summary>
public sealed class AdminGateTests
{
    private sealed class User(Guid? id) : ICurrentUser
    {
        public Guid? UserId => id;
        public bool IsAuthenticated => id is not null;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public Guid GetRequiredUserId() => id ?? throw new InvalidOperationException();
    }

    private sealed class Directory(PrincipalContext? principal) : IPrincipalDirectory
    {
        public Task<PrincipalContext?> GetAsync(Guid userId, CancellationToken token) => Task.FromResult(principal);
    }

    private static async Task<int> StatusAsync(Guid? id, PrincipalContext? principal, bool expectRun)
    {
        var ran = false;
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddLogging().BuildServiceProvider() };
        var result = await AdministrationEndpointModule.AsAdmin(context, new User(id), new Directory(principal), default, _ => { ran = true; return Task.FromResult(Results.Ok()); });
        context.Response.Body = body;
        await result.ExecuteAsync(context);
        Assert.Equal(expectRun, ran);
        return context.Response.StatusCode;
    }

    private static PrincipalContext Principal(Guid id, bool active, params string[] roles) =>
        new(id, active, roles.ToHashSet(StringComparer.Ordinal), new HashSet<string>());

    [Fact]
    public async Task An_unauthenticated_caller_gets_401() => Assert.Equal(401, await StatusAsync(null, null, false));

    [Fact]
    public async Task A_customer_with_no_roles_is_denied()
    {
        var id = Guid.NewGuid();
        Assert.Equal(403, await StatusAsync(id, Principal(id, true), false));
    }

    [Theory]
    [InlineData("STAFF")]
    [InlineData("ARCHITECT")]
    public async Task Staff_and_architects_are_denied_the_admin_surface(string role)
    {
        var id = Guid.NewGuid();
        Assert.Equal(403, await StatusAsync(id, Principal(id, true, role), false));
    }

    [Fact]
    public async Task A_suspended_admin_is_denied()
    {
        var id = Guid.NewGuid();
        Assert.Equal(403, await StatusAsync(id, Principal(id, false, "ADMIN"), false));
    }

    [Fact]
    public async Task An_active_admin_passes()
    {
        var id = Guid.NewGuid();
        Assert.Equal(200, await StatusAsync(id, Principal(id, true, "ADMIN"), true));
    }
}
