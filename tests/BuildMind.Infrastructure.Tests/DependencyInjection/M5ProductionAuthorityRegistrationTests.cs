using System.Security.Cryptography;
using System.Text;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.ArchitectRequests.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Reports.Abstractions;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.DependencyInjection;

public sealed class M5ProductionAuthorityRegistrationTests
{
    private const string Prefix = "M5:ProductionComposition:";
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    [Fact]
    public void Typed_authorities_are_registered_exactly_once_and_scoped()
    {
        var services = new ServiceCollection();
        services.AddM5TrustedAuthorities<FixtureRequirements, FixtureReport, FixtureArchitect>();
        Assert.Equal(3, services.Count);
        Assert.All(services, d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
        Assert.Throws<InvalidOperationException>(() => services.AddM5TrustedAuthorities<FixtureRequirements, FixtureReport, FixtureArchitect>());
        Assert.Equal(3, services.Count);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        Assert.Same(first.ServiceProvider.GetRequiredService<IM5CanonicalReportPolicy>(), first.ServiceProvider.GetRequiredService<IM5CanonicalReportPolicy>());
        Assert.NotSame(first.ServiceProvider.GetRequiredService<IM5CanonicalReportPolicy>(), second.ServiceProvider.GetRequiredService<IM5CanonicalReportPolicy>());
    }

    [Fact]
    public void A_competing_policy_prevents_all_new_registrations()
    {
        var services = new ServiceCollection();
        services.AddScoped<IM5CanonicalArchitectPolicy, FixtureArchitect>();
        Assert.Throws<InvalidOperationException>(() => services.AddM5TrustedAuthorities<FixtureRequirements, FixtureReport, FixtureArchitect>());
        Assert.Single(services);
        Assert.Equal(typeof(IM5CanonicalArchitectPolicy), services[0].ServiceType);
    }

    [Fact]
    public async Task Disabled_composition_does_not_resolve_any_policy()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        await provider.VerifyM5ProductionCompositionAsync(Config());
        await provider.VerifyM5ProductionCompositionAsync(Config((Prefix + "Enabled", "false")));
    }

    [Fact]
    public async Task Enabled_graph_with_missing_services_is_rejected()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.VerifyM5ProductionCompositionAsync(Config((Prefix + "Enabled", "true"))));
        Assert.Contains(nameof(ICurrentUser), ex.Message);
    }

    [Fact]
    public async Task Enabled_canonical_graph_resolves_in_a_fresh_scope_with_test_only_deny_providers()
    {
        var path = Path.GetTempFileName();
        try
        {
            var bytes = Encoding.UTF8.GetBytes("""
                {"ApprovalReference":"SYNTHETIC-TEST-ONLY","Projects":[{"ProjectId":"d1000000-0000-4000-8000-000000000001","Identity":"fixture","Version":"test-v1","SchemaVersion":"test-s1","FloorCountBounds":{"Minimum":1,"Maximum":2},"Rooms":[],"AdditionalSpaces":[],"Relationships":[],"DesignMethods":[],"DesignMethodRequired":false}]}
                """);
            File.WriteAllBytes(path, bytes);
            var config = Config((Prefix + "Enabled", "true"), ("Database:Enabled", "true"),
                (Prefix + "ApprovedFingerprintProfile", M5C01PreparedCommand.FingerprintProfile),
                (Prefix + "FingerprintApprovalReference", "SYNTHETIC-TEST-ONLY"),
                (Prefix + "CataloguePath", path), (Prefix + "CatalogueSha256", Convert.ToHexString(SHA256.HashData(bytes))));
            var services = new ServiceCollection();
            // Graph-only test: no database provider or database access is required to construct these adapters.
            services.AddDbContext<BuildMindDbContext>();
            services.AddScoped<IDbTransactionSource, DbContextTransactionSource>();
            services.AddScoped<TransactionRunner>();
            services.AddSingleton(TimeProvider.System);
            services.AddHttpContextAccessor();
            services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
            services.AddM5TrustedAuthorities<FixtureRequirements, FixtureReport, FixtureArchitect>();
            services.AddM5ProductionComposition(config, true);
            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
            await provider.VerifyM5ProductionCompositionAsync(config);
            await using var scope = provider.CreateAsyncScope();
            Assert.IsType<M5CanonicalReportRepository>(scope.ServiceProvider.GetRequiredService<IReportRepository>());
            Assert.IsType<M5CanonicalArchitectRequestRepository>(scope.ServiceProvider.GetRequiredService<IArchitectRequestRepository>());
            Assert.IsType<M5CatalogueBoundAtomicPort>(scope.ServiceProvider.GetRequiredService<IM5C01AuthoritativeAtomicPort>());
            Assert.IsType<M5ApprovedCatalogueProvider>(scope.ServiceProvider.GetRequiredService<IRequirementCatalogueProvider>());
            Assert.False(scope.ServiceProvider.GetRequiredService<ICurrentUser>().IsAuthenticated);
        }
        finally { File.Delete(path); }
    }

    // Deny-only test fixtures. These types exist only in the test assembly and never grant authorization.
    public sealed class FixtureRequirements : IM5PersistedAuthorityDependenciesCandidate
    {
        public Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, M5AuthorityRequest request,
            RequirementRevision revision, M5ConfirmationObservation? confirmation, CancellationToken token) => Task.FromResult<M5AuthorityObservation?>(null);
    }
    public sealed class FixtureReport : IM5CanonicalReportPolicy
    {
        public Task<bool> AllowSourcesAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, Report report, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> HasVerifiedArtifactReservationAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, Report report, CancellationToken ct) => Task.FromResult(false);
    }
    public sealed class FixtureArchitect : IM5CanonicalArchitectPolicy
    {
        public Task<bool> AllowCreateAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, ArchitectRequest request, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> AllowWithdrawalAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope, ArchitectRequest request, CancellationToken ct) => Task.FromResult(false);
    }
}
