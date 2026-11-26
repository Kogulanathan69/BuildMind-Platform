using System.Text.Json;
using BuildMind.Domain.Entities;

namespace BuildMind.Infrastructure.Persistence.ArchitectRequests;

/// <summary>
/// Isolated M5-owned flat-data snapshot. No table, EF mapping, trusted actor,
/// authorization decision, consent policy decision, or persisted event is implied.
/// The database provider and atomic transaction contract remain owned by M4.
/// </summary>
public sealed record IsolatedArchitectRequestPersistenceSnapshot(
    Guid RequestId,
    Guid ConsentId,
    Guid ProjectId,
    Guid GrantedBy,
    Guid RecipientId,
    Guid? ReportId,
    string DocumentIdsJson,
    string PolicyVersion,
    DateTimeOffset ConsentedAtUtc,
    DateTimeOffset RequestedAtUtc,
    long StateVersion,
    ArchitectRequestStatus Status,
    DateTimeOffset? WithdrawnAtUtc);

/// <summary>
/// Bounded, fail-closed structural mapping for an eventual M4-approved transaction
/// adapter. Absolutely not an authorization gate, durable repository, or delivery API.
/// </summary>
public static class IsolatedArchitectRequestPersistenceSnapshotMapper
{
    public const int MaximumDocuments = 100;
    public const int MaximumPolicyLength = 128;
    public const int MaximumDocumentJsonLength = 4096;

    public static IsolatedArchitectRequestPersistenceSnapshot ToSnapshot(ArchitectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Consent.DocumentIds.Count > MaximumDocuments ||
            request.Consent.PolicyVersion.Length > MaximumPolicyLength)
            throw new ArgumentException("Architect request exceeds provisional snapshot bounds.", nameof(request));

        string documents = JsonSerializer.Serialize(request.Consent.DocumentIds);
        if (documents.Length > MaximumDocumentJsonLength)
            throw new ArgumentException("Architect request document encoding exceeds provisional bounds.", nameof(request));

        return new IsolatedArchitectRequestPersistenceSnapshot(
            request.Id,
            request.Consent.Id,
            request.ProjectId,
            request.RequestedBy,
            request.RecipientId,
            request.Consent.ReportId,
            documents,
            request.Consent.PolicyVersion,
            request.Consent.GrantedAtUtc,
            request.RequestedAtUtc,
            request.StateVersion,
            request.Status,
            request.WithdrawnAtUtc);
    }

    public static ArchitectRequest FromSnapshot(IsolatedArchitectRequestPersistenceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        try
        {
            if (string.IsNullOrWhiteSpace(snapshot.DocumentIdsJson) ||
                snapshot.DocumentIdsJson.Length > MaximumDocumentJsonLength ||
                string.IsNullOrWhiteSpace(snapshot.PolicyVersion) ||
                snapshot.PolicyVersion.Length > MaximumPolicyLength ||
                snapshot.ConsentedAtUtc.Offset != TimeSpan.Zero ||
                snapshot.RequestedAtUtc.Offset != TimeSpan.Zero ||
                (snapshot.WithdrawnAtUtc is { } withdrawn && withdrawn.Offset != TimeSpan.Zero))
                throw new InvalidDataException("Stored architect request violates bounded persistence shape.");

            var documentIds = JsonSerializer.Deserialize<Guid[]>(snapshot.DocumentIdsJson)
                ?? throw new InvalidDataException("Stored document selection is absent.");

            if (documentIds.Length > MaximumDocuments)
                throw new InvalidDataException("Stored document selection exceeds provisional bounds.");

            var consent = new ShareConsent(
                snapshot.ConsentId,
                snapshot.RequestId,
                snapshot.ProjectId,
                snapshot.GrantedBy,
                snapshot.RecipientId,
                snapshot.ReportId,
                documentIds,
                snapshot.PolicyVersion,
                snapshot.ConsentedAtUtc,
                explicitlyGranted: true);

            return ArchitectRequest.Rehydrate(
                consent,
                snapshot.RequestedAtUtc,
                snapshot.StateVersion,
                snapshot.Status,
                snapshot.WithdrawnAtUtc);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException
            or OverflowException)
        {
            // Keep stored identities, document selections, and policy values out of the message.
            throw new InvalidDataException("Stored architect request violates the domain contract.", error);
        }
    }
}
