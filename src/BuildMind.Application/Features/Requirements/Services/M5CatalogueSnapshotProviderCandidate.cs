using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;

namespace BuildMind.Application.Features.Requirements.Services;

/// <summary>Unregistered proposal: immutable, explicitly project-bound policy snapshot.
/// The expected digest must come from a trusted, independently approved source.
/// Digest verification alone does not certify policy approval or project authorization.
/// No runtime registration, mutable reload, fallback catalogue or database access.</summary>
public sealed class M5CatalogueSnapshotProviderCandidate : IRequirementCatalogueProvider
{
    private readonly HashSet<Guid> _projects;
    private readonly RequirementCatalogue _catalogue;

    private M5CatalogueSnapshotProviderCandidate(HashSet<Guid> projects, RequirementCatalogue catalogue)
    { _projects = projects; _catalogue = catalogue; }

    public static M5CatalogueSnapshotProviderCandidate Load(byte[] document, string expectedSha256)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        var bytes = (byte[])document.Clone();
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Catalogue snapshot digest mismatch.");
        using var tree = JsonDocument.Parse(bytes);
        RejectDuplicateProperties(tree.RootElement);
        var input = JsonSerializer.Deserialize<Snapshot>(bytes, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true
        }) ?? throw new InvalidDataException("Catalogue snapshot missing.");
        if (input.ProjectIds is null || input.ProjectIds.Length == 0)
            throw new InvalidDataException("Explicit project bindings are required.");
        var projects = new HashSet<Guid>();
        foreach (var id in input.ProjectIds)
            if (id == Guid.Empty || !projects.Add(id))
                throw new InvalidDataException("Invalid or duplicate project binding.");
        var catalogue = new RequirementCatalogue(input.Version, input.SchemaVersion,
            input.FloorCountBounds, input.Rooms, input.AdditionalSpaces, input.Relationships,
            input.DesignMethods, input.DesignMethodRequired);
        return new(projects, catalogue);
    }

    public Task<RequirementCatalogue?> GetForProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty) throw new ArgumentException("Project identity required.", nameof(projectId));
        return Task.FromResult<RequirementCatalogue?>(_projects.Contains(projectId) ? _catalogue : null);
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate JSON property.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }

    private sealed record Snapshot(Guid[] ProjectIds, string Version, string SchemaVersion,
        RequirementCountBounds FloorCountBounds, RoomCountPolicy[] Rooms,
        AdditionalSpacePolicy[] AdditionalSpaces, RoomRelationshipPolicy[] Relationships,
        string[]? DesignMethods, bool DesignMethodRequired);
}
