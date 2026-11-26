using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence.Mapping;

namespace BuildMind.Infrastructure.Persistence.M5Isolated;

// Explicit snapshot encoding, not a public wire contract. No provider JSON reordering.
internal static class M5ReportCodec
{
    internal sealed record Input(string SchemaVersion, DateTimeOffset CapturedAtUtc, Guid RequirementId,
        Guid ProjectId, long RevisionNumber, string RequirementsSchema, string Catalogue, string Content,
        DateTimeOffset RequirementsCreatedAt, ReportPlanSnapshot Plan, ReportConfirmationSnapshot Confirmation,
        ReportDisclaimer Disclaimer);
    internal sealed record State(Guid Id, Guid ProjectId, Guid RequestedBy, DateTimeOffset RequestedAtUtc,
        Input Snapshot, long StateVersion, ReportStatus Status, ReportArtifact? Artifact,
        DateTimeOffset? CompletedAtUtc, string? FailureCode, DateTimeOffset? FailedAtUtc);
    internal static string Encode(Report r) => M5Payload.Encode(new State(r.Id, r.ProjectId, r.RequestedBy,
        r.RequestedAtUtc, Snapshot(r.InputSnapshot), r.StateVersion, r.Status, r.Artifact,
        r.CompletedAtUtc, r.FailureCode, r.FailedAtUtc));
    internal static Input Snapshot(ReportSnapshot s) => new(s.SchemaVersion, s.CapturedAtUtc, s.Requirements.Id,
        s.ProjectId, s.Requirements.RevisionNumber, s.Requirements.SchemaVersion, s.Requirements.CatalogueVersion,
        RequirementRevisionMapper.SerializeContent(s.Requirements.Content), s.Requirements.CreatedAtUtc,
        s.Plan, s.Confirmation, s.Disclaimer);
    internal static Report Decode(string payload)
    {
        var r = M5Payload.Decode<State>(payload);
        var s = r.Snapshot;
        var requirement = new RequirementRevision(s.RequirementId,s.ProjectId,s.RevisionNumber,s.RequirementsSchema,
            s.Catalogue,RequirementRevisionMapper.DeserializeContent(s.Content),s.RequirementsCreatedAt);
        return Report.Rehydrate(r.Id,r.ProjectId,r.RequestedBy,r.RequestedAtUtc,
            new ReportSnapshot(s.SchemaVersion,s.CapturedAtUtc,requirement,s.Plan,s.Confirmation,s.Disclaimer),
            r.StateVersion,r.Status,r.Artifact,r.CompletedAtUtc,r.FailureCode,r.FailedAtUtc);
    }
    internal static string Immutable(Report r) => Encode(Report.CreatePending(r.Id,r.ProjectId,r.RequestedBy,r.RequestedAtUtc,r.InputSnapshot));
}
internal static class M5Payload
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    internal static string Encode<T>(T item)
    {
        var text=JsonSerializer.Serialize(item);
        if (Encoding.UTF8.GetByteCount(text)>MaxBytes) throw new InvalidDataException("M5 candidate payload limit.");
        return text;
    }
    internal static T Decode<T>(string text) where T:class
    {
        if (Encoding.UTF8.GetByteCount(text)>MaxBytes) throw new InvalidDataException("M5 candidate payload limit.");
        return JsonSerializer.Deserialize<T>(text) ?? throw new InvalidDataException("Missing candidate payload.");
    }
    internal static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
