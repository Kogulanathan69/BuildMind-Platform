using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using Microsoft.Extensions.Configuration;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

// Immutable process-local copy of an operator-approved, project-specific policy file.
// The digest verifies identity, not business approval. The operator must verify approval independently.
internal sealed class M5ApprovedCatalogueProvider : IRequirementCatalogueProvider
{
    private readonly Dictionary<Guid, Entry> entries;
    private sealed record Entry(string Identity, RequirementCatalogue Catalogue);
    private sealed record PolicyFile(string ApprovalReference, ProjectPolicy[] Projects);
    private sealed record ProjectPolicy(Guid ProjectId, string Identity, string Version, string SchemaVersion,
        RequirementCountBounds FloorCountBounds, RoomCountPolicy[] Rooms, AdditionalSpacePolicy[] AdditionalSpaces,
        RoomRelationshipPolicy[] Relationships, string[] DesignMethods, bool DesignMethodRequired);

    private M5ApprovedCatalogueProvider(Dictionary<Guid, Entry> entries) => this.entries = entries;

    internal static M5ApprovedCatalogueProvider Load(IConfiguration config)
    {
        const string section = "M5:ProductionComposition:";
        var path = config[section + "CataloguePath"];
        var digest = config[section + "CatalogueSha256"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            digest is null || digest.Length != 64 || !digest.All(Uri.IsHexDigit))
            throw new InvalidOperationException("M5 approved catalogue path and SHA-256 are required.");
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is <= 0 or > 1048576) throw new InvalidDataException("Invalid policy size.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1 || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Catalogue digest mismatch.");
            // Reject duplicate properties, including nested policy objects; JSON must be unambiguous.
            using var document = JsonDocument.Parse(bytes);
            CheckUniqueProperties(document.RootElement);
            var data = JsonSerializer.Deserialize<PolicyFile>(bytes, new JsonSerializerOptions
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                RespectRequiredConstructorParameters = true,
                RespectNullableAnnotations = true
            }) ?? throw new InvalidDataException("Policy missing.");
            if (string.IsNullOrWhiteSpace(data.ApprovalReference) || data.Projects is null || data.Projects.Length == 0)
                throw new InvalidDataException("Approval reference and project policies required.");
            var result = new Dictionary<Guid, Entry>();
            foreach (var p in data.Projects)
            {
                if (p is null || p.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(p.Identity) ||
                    p.Version is null || p.Version.Length > 64 || p.SchemaVersion is null || p.SchemaVersion.Length > 64 ||
                    p.DesignMethods is null || p.Rooms is null || p.AdditionalSpaces is null || p.Relationships is null)
                    throw new InvalidDataException("Invalid project policy.");
                var catalogue = new RequirementCatalogue(p.Version, p.SchemaVersion, p.FloorCountBounds,
                    p.Rooms, p.AdditionalSpaces, p.Relationships, p.DesignMethods, p.DesignMethodRequired);
                if (!result.TryAdd(p.ProjectId, new Entry(p.Identity, catalogue)))
                    throw new InvalidDataException("Duplicate project policy.");
            }
            return new(result);
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is InvalidOperationException)
        {
            // Do not expose filesystem paths or policy contents in startup errors.
            throw new InvalidOperationException("M5 approved catalogue is invalid, unavailable or does not match its pinned digest.");
        }
    }

    private static void CheckUniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
            {
                if (!seen.Add(p.Name)) throw new InvalidDataException("Duplicate policy property.");
                CheckUniqueProperties(p.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckUniqueProperties(item);
    }

    public Task<RequirementCatalogue?> GetForProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(entries.TryGetValue(projectId, out var entry) ? entry.Catalogue : null);
    }

    internal bool Matches(Guid project, string identity, string version, RequirementCatalogue? observed)
    {
        if (!entries.TryGetValue(project, out var entry) || observed is null) return false;
        var expected = entry.Catalogue;
        return entry.Identity == identity && expected.Version == version && observed.Version == expected.Version &&
            observed.SchemaVersion == expected.SchemaVersion && observed.FloorCountBounds == expected.FloorCountBounds &&
            observed.DesignMethodPolicyAvailable == expected.DesignMethodPolicyAvailable &&
            observed.DesignMethodRequired == expected.DesignMethodRequired && observed.Rooms.SequenceEqual(expected.Rooms) &&
            observed.AdditionalSpaces.SequenceEqual(expected.AdditionalSpaces) && observed.Relationships.SequenceEqual(expected.Relationships) &&
            observed.DesignMethods.SequenceEqual(expected.DesignMethods, StringComparer.Ordinal);
    }
}
