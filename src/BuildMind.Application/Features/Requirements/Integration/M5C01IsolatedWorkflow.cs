using System.Security.Cryptography;
using System.Text;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Requirements.Integration;

// Isolated M5 code only: M4 must supply durable transaction/replay/reconciliation implementation.
// NOT a production registration. Fingerprint profile is provisional until joint freeze.
public enum M5C01OutcomeKind
{
    Saved,
    ConfirmedReplay,
    AccessDenied,
    AuthorizationChanged,
    RequirementRevisionConflict,
    ProjectNotFound,
    FingerprintConflict,
    DependencyUnavailable,
    DependencyTimeout,
    IntegrityFailure,
    CommitOutcomeUnknown
}

public sealed record M5C01Outcome
{
    public M5C01OutcomeKind Kind { get; }
    public Guid? SavedRevisionId { get; }

    public M5C01Outcome(M5C01OutcomeKind kind, Guid? savedRevisionId = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        bool success = kind is M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay;
        if (success && (savedRevisionId is null || savedRevisionId == Guid.Empty))
            throw new ArgumentException("A confirmed outcome requires a revision ID.", nameof(savedRevisionId));
        if (!success && savedRevisionId is not null)
            throw new ArgumentException("Failure must not disclose a revision ID.", nameof(savedRevisionId));
        Kind = kind;
        SavedRevisionId = savedRevisionId;
    }
}

// All identity fields originate at a trusted caller. A replay MUST reuse this same immutable command.
public sealed class M5C01PreparedCommand
{
    public ProjectAuthorizationSnapshot Authority { get; }
    public Guid OperationId { get; }
    public Guid? ExpectedRevisionId { get; }
    public RequirementRevision Revision { get; }
    public string Fingerprint { get; }
    public const string FingerprintProfile = "BuildMind.M5.C01.IsolatedDraft.V1";

    public M5C01PreparedCommand(ProjectAuthorizationSnapshot authority, Guid operationId,
        Guid? expectedRevisionId, RequirementRevision revision)
    {
        Authority = authority ?? throw new ArgumentNullException(nameof(authority));
        Revision = revision ?? throw new ArgumentNullException(nameof(revision));
        if (operationId == Guid.Empty) throw new ArgumentException("Operation ID required.", nameof(operationId));
        if (expectedRevisionId == Guid.Empty) throw new ArgumentException("Empty expected revision invalid.", nameof(expectedRevisionId));
        if (revision.ProjectId != authority.ProjectId || !authority.Version.IsValid)
            throw new ArgumentException("Authorization and revision project mismatch.", nameof(revision));
        if (revision.Id == Guid.Empty || revision.RevisionNumber < 1)
            throw new ArgumentException("Invalid immutable revision.", nameof(revision));
        if (expectedRevisionId is null && revision.RevisionNumber != 1)
            throw new ArgumentException("An initial revision must be number one.", nameof(revision));
        OperationId = operationId;
        ExpectedRevisionId = expectedRevisionId;
        Fingerprint = ComputeFingerprint(authority, operationId, expectedRevisionId, revision);
    }

    // Versioned, typed binary envelope. No database-JSON reserialization.
    // Final canonical profile must be reviewed jointly with M4 before persistence usage.
    private static string ComputeFingerprint(ProjectAuthorizationSnapshot authority, Guid operationId,
        Guid? expectedRevisionId, RequirementRevision revision)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(FingerprintProfile);
            writer.Write(authority.ProjectId.ToByteArray());
            writer.Write(authority.ActorId.ToByteArray());
            writer.Write(authority.Version.Value);
            writer.Write(operationId.ToByteArray());
            writer.Write(expectedRevisionId.HasValue);
            if (expectedRevisionId is { } expected) writer.Write(expected.ToByteArray());
            writer.Write(revision.Id.ToByteArray());
            writer.Write(revision.RevisionNumber);
            writer.Write(revision.CreatedAtUtc.ToUniversalTime().Ticks);
            writer.Write(revision.SchemaVersion);
            writer.Write(revision.CatalogueVersion);
            writer.Write(revision.Content.FloorCount);
            WriteNullable(writer, revision.Content.DesignMethod);
            writer.Write(revision.Content.GroundFloorRooms.Count);
            foreach (var room in revision.Content.GroundFloorRooms)
            {
                writer.Write(room.RoomType);
                writer.Write(room.Count);
            }
            writer.Write(revision.Content.AdditionalSpaces.Count);
            foreach (var space in revision.Content.AdditionalSpaces)
            {
                writer.Write(space.Option);
                WriteNullable(writer, space.OtherText);
            }
            writer.Write(revision.Content.Relationships.Count);
            foreach (var relationship in revision.Content.Relationships)
            {
                writer.Write(relationship.SourceRoomType);
                writer.Write(relationship.TargetRoomType);
                writer.Write(relationship.Kind);
            }
        }
        return Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
    }

    private static void WriteNullable(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null) writer.Write(value);
    }
}

// M4-owned implementation must atomically enforce ownership/version, head CAS, operation fingerprint
// uniqueness, durable outcome recording, and authoritative unknown-commit reconciliation.
// A test fake is NOT a substitute for M4's real disposable-MySQL validation.
public interface IM5C01IsolatedProtectedWritePort
{
    Task<M5C01Outcome> ExecuteOnceAsync(M5C01PreparedCommand command, CancellationToken token);
    Task<M5C01Outcome> ReconcileReadOnlyAsync(Guid projectId, Guid operationId,
        string fingerprint, CancellationToken token);
}

public sealed class M5C01IsolatedWorkflow
{
    private readonly IsolatedRequirementAuthorizationPreparation _prepare;
    private readonly IM5C01IsolatedProtectedWritePort _write;

    public M5C01IsolatedWorkflow(IsolatedRequirementAuthorizationPreparation prepare,
        IM5C01IsolatedProtectedWritePort write)
    {
        _prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
        _write = write ?? throw new ArgumentNullException(nameof(write));
    }

    public async Task<M5C01Outcome> ExecuteOnceAsync(Guid projectId, Guid operationId,
        Guid? expectedRevisionId, RequirementRevision validatedImmutableRevision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty) throw new ArgumentException("Project required.", nameof(projectId));
        if (operationId == Guid.Empty) throw new ArgumentException("Operation required.", nameof(operationId));
        if (expectedRevisionId == Guid.Empty) throw new ArgumentException("Expected revision invalid.", nameof(expectedRevisionId));
        ArgumentNullException.ThrowIfNull(validatedImmutableRevision);
        if (validatedImmutableRevision.ProjectId != projectId)
            throw new ArgumentException("Revision project mismatch.", nameof(validatedImmutableRevision));

        var authority = await _prepare.PrepareAsync(projectId, token).ConfigureAwait(false);
        if (authority is null) return new M5C01Outcome(M5C01OutcomeKind.AccessDenied);
        var command = new M5C01PreparedCommand(authority, operationId, expectedRevisionId, validatedImmutableRevision);
        token.ThrowIfCancellationRequested();
        // Exactly one call. No automatic retry or read-after-unknown-commit.
        var result = await _write.ExecuteOnceAsync(command, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Protected write returned no outcome; commit may be uncertain.");
        if (result.Kind is M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay)
        {
            if (result.SavedRevisionId != validatedImmutableRevision.Id)
                throw new InvalidOperationException("Inconsistent persisted receipt; never retry blindly.");
        }
        return result;
    }

    // Explicit read-only reconciliation. Never dispatches a write or reports success from an unknown receipt.
    public async Task<M5C01Outcome> ReconcileReadOnlyAsync(M5C01PreparedCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        token.ThrowIfCancellationRequested();
        // Fresh trusted ownership/version check BEFORE protected reconciliation.
        // This is a preflight only. M4 must separately authorize its durable read transaction.
        var fresh = await _prepare.PrepareAsync(command.Authority.ProjectId, token).ConfigureAwait(false);
        if (fresh is null)
            return new M5C01Outcome(M5C01OutcomeKind.AccessDenied);
        var freshness = M5C01IsolatedReconciliationGuard.EvaluateAuthority(command.Authority, fresh);
        if (freshness is not null)
            return new M5C01Outcome(freshness.Value);
        token.ThrowIfCancellationRequested();
        M5C01IsolatedReconciliationGuard.ValidateFingerprint(command.Fingerprint);
        var result = await _write.ReconcileReadOnlyAsync(
            command.Authority.ProjectId, command.OperationId, command.Fingerprint, token)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reconciliation returned no authoritative result.");
        if (result.Kind is M5C01OutcomeKind.Saved or M5C01OutcomeKind.ConfirmedReplay)
        {
            if (result.SavedRevisionId != command.Revision.Id)
                throw new InvalidOperationException("Reconciliation receipt identity mismatch.");
        }
        return result;
    }
}