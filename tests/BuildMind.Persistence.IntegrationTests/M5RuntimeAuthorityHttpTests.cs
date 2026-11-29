using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using BuildMind.API.Documentation;
using BuildMind.API.Endpoints.Requirements;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace BuildMind.Persistence.IntegrationTests;

public sealed partial class M5CanonicalConfirmationMySqlTests
{
    private sealed class RuntimeTestCatalogue : IRequirementCatalogueProvider
    {
        public Task<RequirementCatalogue?> GetForProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult<RequirementCatalogue?>(new("synthetic-lifecycle-v1", "requirements-v1", new(1,3),
                [new RoomCountPolicy("bedroom", new(1,4), true)], [], [], ["METHOD"], false));
    }

    [Fact]
    public async Task RuntimeAuthority_RealJwt_CurrentExactConfirmationRevocationAndSwagger()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        var other = Guid.NewGuid();
        await using (var seed = Context(db))
        {
            var email = $"{other:N}@example.invalid";
            seed.Add(new UserRecord { Id = other, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic",
                IsActive = true, TokenVersion = 1, CreatedAtUtc = DateTimeOffset.UtcNow });
            await seed.SaveChangesAsync();
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", Args = [] });
        builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, 0); k.AddServerHeader = false; });
        builder.Logging.ClearProviders();
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false; o.IncludeErrorDetails = false;
            o.TokenValidationParameters = new() { ValidateIssuer = true, ValidIssuer = "m5-runtime-test", ValidateAudience = true,
                ValidAudience = "m5-tests", ValidateIssuerSigningKey = true, IssuerSigningKey = key, ValidateLifetime = true, ClockSkew = TimeSpan.Zero };
        });
        builder.Services.AddAuthorization(); builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        builder.Services.AddScoped<BuildMindDbContext>(_ => Context(db));
        builder.Services.AddScoped<TransactionRunner>(s => new(new DbContextTransactionSource(s.GetRequiredService<BuildMindDbContext>())));
        builder.Services.AddScoped<IProjectAuthorizationPort, ProjectAuthorizationReader>();
        builder.Services.AddScoped<IUserSecurityStateReader>(s => new UserSessionStore(s.GetRequiredService<BuildMindDbContext>(), s.GetRequiredService<TransactionRunner>()));
        builder.Services.AddSingleton<IRequirementCatalogueProvider, RuntimeTestCatalogue>();
        builder.Services.AddM5RuntimeAuthority();
        builder.Services.AddSingleton<IApiEndpointModule, M5AuthorityEndpointModule>();
        builder.AddBuildMindDevelopmentSwagger(bearerAuthenticationEnabled: true);
        builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemDetailsDefaults.Apply);
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        await using var app = builder.Build();
        app.UseExceptionHandler(); app.UseStatusCodePages(); app.UseBuildMindDevelopmentSwagger();
        app.UseAuthentication(); app.UseMiddleware<ActiveSessionMiddleware>(); app.UseAuthorization(); app.MapBuildMindApiV1();
        await app.StartAsync();
        using var anonymous = Client(null);
        using var owner = Client(f.Scope.ActorId);
        using var outsider = Client(other);
        using var invalid = Client(f.Scope.ActorId, invalid: true);
        var route = $"/api/v1/projects/{f.Scope.ProjectId}/requirements/authority";
        var exact = $"{route}/{f.Revision.Id}";
        using (var denied = await anonymous.GetAsync(route)) Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using (var denied = await invalid.GetAsync(route)) Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using (var denied = await outsider.GetAsync(route)) Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using (var response = await owner.GetAsync(route))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Unconfirmed", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(f.Revision.Id, json.RootElement.GetProperty("requirementsSnapshot").GetProperty("revisionId").GetGuid());
            Assert.Equal(1L, json.RootElement.GetProperty("authorizationVersion").GetInt64());
        }
        var id = Guid.NewGuid();
        using (var denied = await owner.PostAsJsonAsync(exact + "/confirm", new M5ConfirmHttpRequest(id, false))) Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        using (var accepted = await owner.PostAsJsonAsync(exact + "/confirm", new M5ConfirmHttpRequest(id, true)))
        {
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
            Assert.Equal("Confirmed", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("Incomplete", json.RootElement.GetProperty("readinessStatus").GetString()); // no confirmed land
            Assert.Equal(id, json.RootElement.GetProperty("confirmationId").GetGuid());
        }
        using (var replay = await owner.PostAsJsonAsync(exact + "/confirm", new M5ConfirmHttpRequest(id, true))) Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using (var conflict = await owner.PostAsJsonAsync(exact + "/confirm", new M5ConfirmHttpRequest(Guid.NewGuid(), true))) Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var stale = await owner.GetAsync(route + "/" + Guid.NewGuid())) Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var operation = Guid.NewGuid();
        using (var revoked = await owner.PostAsJsonAsync(exact + "/revoke", new M5RevokeHttpRequest(id, operation))) Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        using (var revoked = await owner.GetAsync(exact))
        {
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
            using var json = JsonDocument.Parse(await revoked.Content.ReadAsStringAsync());
            Assert.Equal("Revoked", json.RootElement.GetProperty("status").GetString());
        }
        using (var doc = JsonDocument.Parse(await anonymous.GetStringAsync(SwaggerConfiguration.DocumentPath)))
        {
            var paths = doc.RootElement.GetProperty("paths");
            foreach (var suffix in new[] { "", "/{revisionId}", "/{revisionId}/confirm", "/{revisionId}/revoke" })
            {
                var endpoint = paths.GetProperty("/api/v1/projects/{projectId}/requirements/authority" + suffix);
                Assert.True(endpoint.GetProperty(suffix.EndsWith("confirm") || suffix.EndsWith("revoke") ? "post" : "get").TryGetProperty("security", out _));
            }
        }
        await using (var c = Context(db))
            Assert.Equal(1, await c.Set<UserRecord>().Where(u => u.Id == f.Scope.ActorId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenVersion, 2L)));
        using (var staleSession = await owner.GetAsync(route)) Assert.Equal(HttpStatusCode.Unauthorized, staleSession.StatusCode);
        await app.StopAsync();

        HttpClient Client(Guid? actor, bool invalid = false)
        {
            var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
            if (actor is { } subject)
            {
                var token = new JwtSecurityToken("m5-runtime-test", "m5-tests", [new Claim("sub", subject.ToString()), new Claim("tv", "1")],
                    DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5), new SigningCredentials(invalid ? new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) : key, SecurityAlgorithms.HmacSha256));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
            }
            return client;
        }
    }
}
