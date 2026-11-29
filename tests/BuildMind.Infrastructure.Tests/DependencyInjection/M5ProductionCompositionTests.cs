using System.Security.Cryptography;
using System.Text;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.API.Security;
using BuildMind.Infrastructure;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.DependencyInjection;

public sealed class M5ProductionCompositionTests
{
    private const string Prefix = "M5:ProductionComposition:";
    private static readonly Guid Project = Guid.Parse("d1000000-0000-4000-8000-000000000001");
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    [Fact]
    public void Default_off_does_not_register_canonical_ports()
    {
        var services = new ServiceCollection();
        services.AddM5ProductionComposition(Config(), false);
        Assert.Empty(services);
    }

    [Fact]
    public void Enabled_without_authentication_is_rejected()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddM5ProductionComposition(Config((Prefix+"Enabled", "true")), false));
        Assert.Empty(services);
    }

    [Fact]
    public void Enabled_without_contract_approval_is_rejected()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddM5ProductionComposition(Config((Prefix+"Enabled", "true"), ("Database:Enabled", "true")), true));
        Assert.Empty(services);
    }

    [Fact]
    public void Missing_real_policy_authority_fails_before_registration()
    {
        var services = new ServiceCollection();
        services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        var config = Config((Prefix+"Enabled", "true"), ("Database:Enabled", "true"),
            (Prefix+"ApprovedFingerprintProfile", M5C01PreparedCommand.FingerprintProfile),
            (Prefix+"FingerprintApprovalReference", "SYNTHETIC-TEST-ONLY"));
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddM5ProductionComposition(config, true));
        Assert.Contains(nameof(IM5PersistedAuthorityDependenciesCandidate), exception.Message);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IM5C01AuthoritativeAtomicPort));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IRequirementCatalogueProvider));
    }

    // Synthetic values exist only in test fixtures; never emitted into deployment configuration.
    private static string SyntheticJson => """
        {"ApprovalReference":"SYNTHETIC-TEST-ONLY","Projects":[{"ProjectId":"d1000000-0000-4000-8000-000000000001","Identity":"fixture","Version":"test-v1","SchemaVersion":"test-s1","FloorCountBounds":{"Minimum":1,"Maximum":2},"Rooms":[],"AdditionalSpaces":[],"Relationships":[],"DesignMethods":[],"DesignMethodRequired":false}]}
        """;
    private static IConfiguration FileConfig(string path, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        File.WriteAllBytes(path, bytes);
        return Config((Prefix+"CataloguePath", path), (Prefix+"CatalogueSha256", Convert.ToHexString(SHA256.HashData(bytes))));
    }

    [Fact]
    public async Task Pinned_catalogue_is_project_scoped_and_immutable()
    {
        var path = Path.GetTempFileName();
        try
        {
            var provider = M5ApprovedCatalogueProvider.Load(FileConfig(path, SyntheticJson));
            var policy = await provider.GetForProjectAsync(Project, default);
            Assert.NotNull(policy);
            Assert.Equal("test-v1", policy.Version);
            Assert.True(provider.Matches(Project, "fixture", "test-v1", policy));
            Assert.False(provider.Matches(Project, "other", "test-v1", policy));
            Assert.Null(await provider.GetForProjectAsync(Guid.NewGuid(), default));
            File.WriteAllText(path, "changed");
            Assert.Same(policy, await provider.GetForProjectAsync(Project, default));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Changed_digest_is_rejected()
    {
        var path = Path.GetTempFileName();
        try
        {
            var config = FileConfig(path, SyntheticJson);
            File.AppendAllText(path, " ");
            Assert.Throws<InvalidOperationException>(() => M5ApprovedCatalogueProvider.Load(config));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Duplicate_json_policy_keys_are_rejected()
    {
        var path = Path.GetTempFileName();
        try
        {
            var json = SyntheticJson.Replace("\"ApprovalReference\":", "\"ApprovalReference\":\"duplicate\",\"ApprovalReference\":", StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => M5ApprovedCatalogueProvider.Load(FileConfig(path, json)));
        }
        finally { File.Delete(path); }
    }
}
