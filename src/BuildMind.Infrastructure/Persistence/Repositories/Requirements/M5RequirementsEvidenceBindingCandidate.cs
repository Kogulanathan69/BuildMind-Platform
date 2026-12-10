using System.Security.Cryptography;
using System.Text;
using BuildMind.Domain.Entities;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

/// <summary>
/// Proposed isolated M5/M3 evidence-binding contract.
/// Matching bindings does not establish trusted validator provenance,
/// customer confirmation, readiness, authorization or current applicability.
/// No DI or production integration is implied.
/// </summary>
internal sealed record M5RequirementsEvidenceBindingCandidate(
    Guid ProjectId,
    Guid PlanId,
    Guid CandidateId,
    Guid RequirementsRevisionId,
    long RequirementsRevisionNumber,
    long AuthorizationVersion,
    string SchemaVersion,
    string CatalogueIdentity,
    string CatalogueVersion,
    string GeometrySha256,
    string SnapshotSha256);

internal static class M5RequirementsEvidenceBinding
{
    internal const string FormatVersion =
        "buildmind-m5-snapshot-candidate-v1";

    internal static M5RequirementsEvidenceBindingCandidate Capture(
        RequirementRevision snapshot,
        Guid projectId,
        Guid planId,
        Guid candidateId,
        long authorizationVersion,
        string catalogueIdentity,
        string catalogueVersion,
        string geometrySha256)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (projectId == Guid.Empty ||
            planId == Guid.Empty ||
            candidateId == Guid.Empty)
        {
            throw new ArgumentException(
                "Project, plan and candidate identities are required.");
        }

        if (snapshot.ProjectId != projectId)
        {
            throw new ArgumentException(
                "Requirements snapshot project mismatch.");
        }

        if (authorizationVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(authorizationVersion));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            catalogueIdentity);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            catalogueVersion);

        if (!string.Equals(
                snapshot.CatalogueVersion,
                catalogueVersion,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Catalogue version mismatch.");
        }

        if (geometrySha256 is null ||
            geometrySha256.Length != 64 ||
            !geometrySha256.All(Uri.IsHexDigit))
        {
            throw new ArgumentException(
                "Invalid geometry SHA256 digest.");
        }

        return new M5RequirementsEvidenceBindingCandidate(
            projectId,
            planId,
            candidateId,
            snapshot.Id,
            snapshot.RevisionNumber,
            authorizationVersion,
            snapshot.SchemaVersion,
            catalogueIdentity,
            catalogueVersion,
            geometrySha256.ToUpperInvariant(),
            ComputeSnapshotDigest(snapshot));
    }

    /// <summary>
    /// Compares independently constructed expected and claimed bindings.
    /// This is not signature verification or an authority decision.
    /// </summary>
    internal static bool MatchesInputs(
        M5RequirementsEvidenceBindingCandidate? expected,
        M5RequirementsEvidenceBindingCandidate? claimed)
        => expected is not null &&
           claimed is not null &&
           expected == claimed;

    /// <summary>
    /// Candidate digest format. Uses explicit field ordering and
    /// length-prefixed UTF8 values. Collection ordering is preserved.
    /// Compute from the authoritative rehydrated snapshot.
    /// Requires joint agreement before interoperability use.
    /// </summary>
    internal static string ComputeSnapshotDigest(
        RequirementRevision snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(
            stream,
            new UTF8Encoding(false, true),
            leaveOpen: true))
        {
            writer.Write(FormatVersion);
            writer.Write(snapshot.ProjectId.ToString("D"));
            writer.Write(snapshot.Id.ToString("D"));
            writer.Write(snapshot.RevisionNumber);
            writer.Write(snapshot.SchemaVersion);
            writer.Write(snapshot.CatalogueVersion);
            writer.Write(snapshot.CreatedAtUtc.UtcDateTime.Ticks);

            var content = snapshot.Content;

            writer.Write(content.FloorCount);

            writer.Write(content.GroundFloorRooms.Count);

            foreach (var room in content.GroundFloorRooms)
            {
                writer.Write(room.RoomType);
                writer.Write(room.Count);
            }

            writer.Write(content.AdditionalSpaces.Count);

            foreach (var space in content.AdditionalSpaces)
            {
                writer.Write(space.Option);
                WriteNullable(writer, space.OtherText);
            }

            writer.Write(content.Relationships.Count);

            foreach (var relation in content.Relationships)
            {
                writer.Write(relation.SourceRoomType);
                writer.Write(relation.TargetRoomType);
                writer.Write(relation.Kind);
            }

            WriteNullable(writer, content.DesignMethod);
        }

        return Convert.ToHexString(
            SHA256.HashData(stream.ToArray()));
    }

    private static void WriteNullable(
        BinaryWriter writer,
        string? value)
    {
        writer.Write(value is not null);

        if (value is not null)
            writer.Write(value);
    }
}