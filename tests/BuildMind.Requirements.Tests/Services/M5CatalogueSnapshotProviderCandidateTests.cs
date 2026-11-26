using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Services;

namespace BuildMind.Requirements.Tests.Services;

public sealed class M5CatalogueSnapshotProviderCandidateTests
{
    private static readonly Guid Project = SyntheticRequirementFixtures.ProjectId;
    private static byte[] Document(Guid[]? ids = null, string[]? methods = null, int minimumFloors = 1,
        bool unavailableMethods = false) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        projectIds = ids ?? new[] { Project },
        version = SyntheticRequirementFixtures.Version,
        schemaVersion = SyntheticRequirementFixtures.Schema,
        floorCountBounds = new RequirementCountBounds(minimumFloors, 3),
        rooms = SyntheticRequirementFixtures.Rooms(),
        additionalSpaces = SyntheticRequirementFixtures.Spaces(),
        relationships = SyntheticRequirementFixtures.Relationships(),
        designMethods = unavailableMethods ? null : methods ?? new[] { "METHOD_A" },
        designMethodRequired = false
    }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static M5CatalogueSnapshotProviderCandidate Load(byte[] bytes) =>
        M5CatalogueSnapshotProviderCandidate.Load(bytes, Hash(bytes));

    [Fact] public async Task Exact_project_and_policy_validate()
    {
        var second = Guid.NewGuid();
        var provider = Load(Document(new[] { Project, second }));
        var policy = await provider.GetForProjectAsync(Project, default);
        Assert.NotNull(policy);
        Assert.Same(policy, await provider.GetForProjectAsync(second, default));
        SyntheticRequirementFixtures.AssertValid(RequirementContractValidator.Validate(SyntheticRequirementFixtures.Request(), policy));
    }
    [Fact] public async Task Unbound_project_has_no_fallback()
    {
        var policy = await Load(Document()).GetForProjectAsync(Guid.NewGuid(), default);
        Assert.Null(policy);
        Assert.Equal(RequirementValidationStatus.PolicyUnavailable, RequirementContractValidator.Validate(SyntheticRequirementFixtures.Request(), policy).Status);
    }
    [Fact] public async Task Client_version_does_not_select_policy()
    {
        var policy = await Load(Document()).GetForProjectAsync(Project, default);
        var result = RequirementContractValidator.Validate(SyntheticRequirementFixtures.Request(version: "stale"), policy);
        Assert.Contains(result.Issues, x => x.Code == "CATALOGUE_VERSION_MISMATCH");
        Assert.NotEqual(RequirementValidationStatus.Valid, result.Status);
    }
    [Fact] public void Tampered_document_is_rejected()
    {
        var bytes = Document(); var hash = Hash(bytes); bytes[0] = 0;
        Assert.Throws<InvalidDataException>(() => M5CatalogueSnapshotProviderCandidate.Load(bytes, hash));
    }
    [Fact] public async Task Loaded_snapshot_is_independent_of_input_bytes()
    {
        var bytes = Document(); var provider = Load(bytes); Array.Clear(bytes, 0, bytes.Length);
        var policy = await provider.GetForProjectAsync(Project, default);
        Assert.Equal(SyntheticRequirementFixtures.Version, policy!.Version);
        SyntheticRequirementFixtures.AssertReadOnly(policy.Rooms);
    }
    [Fact] public void Duplicate_binding_is_rejected() => Assert.Throws<InvalidDataException>(() => Load(Document(new[] { Project, Project })));
    [Fact] public void Empty_binding_is_rejected() => Assert.Throws<InvalidDataException>(() => Load(Document(Array.Empty<Guid>())));
    [Fact] public void Invalid_floor_bounds_are_rejected() => Assert.Throws<ArgumentException>(() => Load(Document(minimumFloors: 4)));
    [Fact] public void Duplicate_json_properties_are_rejected() => Assert.Throws<InvalidDataException>(() => Load(Encoding.UTF8.GetBytes("{\"version\":\"a\",\"version\":\"b\"}")));
    [Fact] public void Unknown_json_properties_are_rejected()
    {
        var json = Encoding.UTF8.GetString(Document());
        Assert.ThrowsAny<JsonException>(() => Load(Encoding.UTF8.GetBytes(json.Insert(1, "\"unexpected\":true,"))));
    }
    [Fact] public void Missing_required_property_is_rejected()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(Document())!.AsObject();
        json.Remove("designMethodRequired");
        Assert.ThrowsAny<JsonException>(() => Load(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }
    [Fact] public async Task Unavailable_and_empty_method_policies_remain_distinct()
    {
        var unavailable = await Load(Document(unavailableMethods: true)).GetForProjectAsync(Project, default);
        var empty = await Load(Document(methods: Array.Empty<string>())).GetForProjectAsync(Project, default);
        Assert.False(unavailable!.DesignMethodPolicyAvailable);
        Assert.True(empty!.DesignMethodPolicyAvailable);
        Assert.Empty(empty.DesignMethods);
    }
    [Fact] public async Task Cancellation_and_empty_identity_are_rejected()
    {
        var provider = Load(Document());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await provider.GetForProjectAsync(Project, new CancellationToken(true)); });
        await Assert.ThrowsAsync<ArgumentException>(async () => { await provider.GetForProjectAsync(Guid.Empty, default); });
    }
}
