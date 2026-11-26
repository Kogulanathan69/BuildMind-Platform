using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal enum M5ConfirmationStatus { Confirmed, Revoked, Missing, Denied, Stale, Conflict }
internal sealed record M5ConfirmationResult(M5ConfirmationStatus Status, M5ConfirmationObservation? Observation = null);

// PROPOSAL: no DI, no canonical migration. Caller owns ReadCommitted transaction.
// Project -> session -> requirements head -> confirmation. M4 must reconcile all paths.
// One immutable confirmation per revision; revocation is terminal for that revision.
internal sealed class M5PersistedConfirmationCandidate(BuildMindDbContext context)
{
    internal const string ProposedSchema = """
        CREATE TABLE m5_requirements_confirmation_candidate (
          project_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
          revision_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
          confirmation_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          revision_number BIGINT NOT NULL,
          snapshot_sha256 CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
          confirmed_actor_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
          confirmed_auth_version BIGINT NOT NULL,
          confirmed_at_utc DATETIME(6) NOT NULL,
          revoked_at_utc DATETIME(6) NULL,
          revoked_actor_id CHAR(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
          revoke_operation_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NULL,
          PRIMARY KEY (project_id, revision_id),
          UNIQUE KEY uq_m5_confirmation_id (confirmation_id),
          UNIQUE KEY uq_m5_revoke_operation (revoke_operation_id),
          KEY ix_m5_confirmation_actor (confirmed_actor_id),
          KEY ix_m5_revocation_actor (revoked_actor_id),
          CONSTRAINT fk_m5_confirmation_revision FOREIGN KEY (project_id, revision_id)
            REFERENCES requirement_revisions (project_id, id) ON DELETE RESTRICT,
          CONSTRAINT fk_m5_confirmation_actor FOREIGN KEY (confirmed_actor_id)
            REFERENCES users (id) ON DELETE RESTRICT,
          CONSTRAINT fk_m5_revocation_actor FOREIGN KEY (revoked_actor_id)
            REFERENCES users (id) ON DELETE RESTRICT,
          CHECK (revision_number > 0 AND confirmed_auth_version > 0),
          CHECK ((revoked_at_utc IS NULL AND revoked_actor_id IS NULL AND revoke_operation_id IS NULL)
              OR (revoked_at_utc IS NOT NULL AND revoked_actor_id IS NOT NULL AND revoke_operation_id IS NOT NULL AND revoked_at_utc >= confirmed_at_utc))
        ) ENGINE=InnoDB
        """;
    internal const string ProposedDownSchema = "DROP TABLE m5_requirements_confirmation_candidate";

    // trustedSessionVersion is from the authenticated server principal, not the request body.
    internal Task<M5ConfirmationResult> ReadAsync(ProjectAuthorizationSnapshot scope, long trustedSessionVersion,
        Guid revisionId, CancellationToken token) => ExecuteAsync(scope, trustedSessionVersion, revisionId, Guid.Empty, Guid.Empty, 0, token);
    internal Task<M5ConfirmationResult> ConfirmAsync(ProjectAuthorizationSnapshot scope, long trustedSessionVersion,
        Guid revisionId, Guid confirmationId, CancellationToken token) => ExecuteAsync(scope, trustedSessionVersion, revisionId, confirmationId, Guid.Empty, 1, token);
    internal Task<M5ConfirmationResult> RevokeAsync(ProjectAuthorizationSnapshot scope, long trustedSessionVersion,
        Guid revisionId, Guid confirmationId, Guid operationId, CancellationToken token) => ExecuteAsync(scope, trustedSessionVersion, revisionId, confirmationId, operationId, 2, token);

    private async Task<M5ConfirmationResult> ExecuteAsync(ProjectAuthorizationSnapshot scope, long session,
        Guid revisionId, Guid confirmationId, Guid operationId, int action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        var tx = context.Database.CurrentTransaction ?? throw new InvalidOperationException("Caller transaction required.");
        if (tx.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted) throw new InvalidOperationException("ReadCommitted required.");
        if (revisionId == Guid.Empty || (action != 0 && confirmationId == Guid.Empty) || (action == 2 && operationId == Guid.Empty))
            throw new ArgumentException("Exact identities required.");
        if (session <= 0 || !await new ProjectMutationAuthorization(context).LockAndCheckAsync(scope.ProjectId, scope.ActorId, scope.Version.Value, token))
            return new(M5ConfirmationStatus.Denied);
        var sessions = await context.Database.SqlQuery<SessionRow>($"""
            SELECT is_active AS IsActive, token_version AS TokenVersion FROM users WHERE id = {scope.ActorId} FOR UPDATE
            """).ToListAsync(token);
        var account = sessions.SingleOrDefault();
        if (account is null || !account.IsActive || account.TokenVersion != session) return new(M5ConfirmationStatus.Denied);
        var applicable = await new M5ApplicableRequirementsCandidate(context).VerifyAsync(scope, revisionId, token);
        if (applicable.Status != M5ApplicableRequirementsStatus.Current)
            return new(applicable.Status switch { M5ApplicableRequirementsStatus.Denied => M5ConfirmationStatus.Denied,
                M5ApplicableRequirementsStatus.Stale => M5ConfirmationStatus.Stale, M5ApplicableRequirementsStatus.Missing => M5ConfirmationStatus.Missing,
                _ => throw new InvalidDataException("Unknown applicability.") });
        var snapshot = applicable.Snapshot ?? throw new InvalidDataException("Snapshot absent.");
        var digest = M5RequirementsEvidenceBinding.ComputeSnapshotDigest(snapshot);
        var project = scope.ProjectId.ToString("D"); var revision = revisionId.ToString("D"); var actor = scope.ActorId.ToString("D");
        var id = confirmationId.ToString("D"); var op = operationId.ToString("D");
        async Task<ConfirmationRow?> ReadRow() => (await context.Database.SqlQuery<ConfirmationRow>($"""
            SELECT confirmation_id AS ConfirmationId, revision_number AS RevisionNumber, snapshot_sha256 AS SnapshotSha256,
              confirmed_actor_id AS ConfirmedActorId, confirmed_auth_version AS ConfirmedAuthVersion,
              confirmed_at_utc AS ConfirmedAtUtc, revoked_at_utc AS RevokedAtUtc,
              revoked_actor_id AS RevokedActorId, revoke_operation_id AS RevokeOperationId
            FROM m5_requirements_confirmation_candidate WHERE project_id = {project} AND revision_id = {revision} FOR UPDATE
            """).ToListAsync(token)).SingleOrDefault();
        var row = await ReadRow();
        if (row is null && action == 1)
        {
            var count = await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO m5_requirements_confirmation_candidate
                (project_id, revision_id, confirmation_id, revision_number, snapshot_sha256, confirmed_actor_id, confirmed_auth_version, confirmed_at_utc)
                VALUES ({project}, {revision}, {id}, {snapshot.RevisionNumber}, {digest}, {actor}, {scope.Version.Value}, UTC_TIMESTAMP(6))
                """, token);
            if (count != 1) throw new InvalidDataException("Confirmation insert failed.");
            row = await ReadRow() ?? throw new InvalidDataException("Confirmation readback absent.");
        }
        if (row is null) return new(M5ConfirmationStatus.Missing);
        if (row.RevisionNumber != snapshot.RevisionNumber || row.SnapshotSha256 != digest ||
            row.ConfirmationId == Guid.Empty ||
            row.ConfirmedActorId != scope.ActorId || row.ConfirmedAuthVersion != scope.Version.Value)
            return new(M5ConfirmationStatus.Conflict);
        var persistedId = row.ConfirmationId;
        var confirmed = new DateTimeOffset(DateTime.SpecifyKind(row.ConfirmedAtUtc, DateTimeKind.Utc));
        if (confirmed < snapshot.CreatedAtUtc) return new(M5ConfirmationStatus.Conflict);
        if (action != 0 && persistedId != confirmationId) return new(M5ConfirmationStatus.Conflict);
        if (row.RevokedAtUtc is not null)
            return new(action == 0 || (action == 2 && row.RevokeOperationId == operationId && row.RevokedActorId == scope.ActorId)
                ? M5ConfirmationStatus.Revoked : M5ConfirmationStatus.Conflict);
        if (action == 2)
        {
            var count = await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE m5_requirements_confirmation_candidate SET revoked_at_utc = UTC_TIMESTAMP(6),
                revoked_actor_id = {actor}, revoke_operation_id = {op}
                WHERE project_id = {project} AND revision_id = {revision} AND confirmation_id = {id} AND revoked_at_utc IS NULL
                """, token);
            if (count != 1) throw new InvalidDataException("Revocation update failed.");
            return new(M5ConfirmationStatus.Revoked);
        }
        return new(M5ConfirmationStatus.Confirmed, new(persistedId, scope.ProjectId, revisionId, snapshot.RevisionNumber, digest, confirmed));
    }
    private sealed class SessionRow { public bool IsActive { get; set; } public long TokenVersion { get; set; } }
    // MySql.Data materializes CHAR(36) UUID columns as Guid, not String.
    private sealed class ConfirmationRow
    {
        public Guid ConfirmationId { get; set; }
        public long RevisionNumber { get; set; }
        public string SnapshotSha256 { get; set; } = "";
        public Guid ConfirmedActorId { get; set; }
        public long ConfirmedAuthVersion { get; set; }
        public DateTime ConfirmedAtUtc { get; set; }
        public DateTime? RevokedAtUtc { get; set; }
        public Guid? RevokedActorId { get; set; }
        public Guid? RevokeOperationId { get; set; }
    }
}

// Remaining authorities must come from trusted server repositories in the same transaction.
// The adapter replaces any externally supplied confirmation and requirements snapshot with persisted values.
internal interface IM5PersistedAuthorityDependenciesCandidate
{
    Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope,
        M5AuthorityRequest request, RequirementRevision revision, M5ConfirmationObservation? confirmation, CancellationToken token);
}

internal sealed class M5PersistedRequirementsAuthorityCandidate(BuildMindDbContext expectedContext,
    long trustedSessionVersion, IM5PersistedAuthorityDependenciesCandidate dependencies) : IM5JointRequirementsAuthorityCandidate
{
    public async Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope,
        M5AuthorityRequest request, CancellationToken token)
    {
        if (!ReferenceEquals(context, expectedContext)) throw new InvalidOperationException("Context mismatch.");
        var tx = context.Database.CurrentTransaction ?? throw new InvalidOperationException("Caller transaction required.");
        var confirmation = await new M5PersistedConfirmationCandidate(context).ReadAsync(scope, trustedSessionVersion, request.RequirementsRevisionId, token);
        if (confirmation.Status is not (M5ConfirmationStatus.Confirmed or M5ConfirmationStatus.Missing)) return null;
        var current = await new M5ApplicableRequirementsCandidate(context).VerifyAsync(scope, request.RequirementsRevisionId, token);
        if (current.Status != M5ApplicableRequirementsStatus.Current || current.Snapshot is null) return null;
        var observation = await dependencies.ReadAsync(context, scope, request, current.Snapshot, confirmation.Observation, token);
        if (!ReferenceEquals(tx, context.Database.CurrentTransaction)) throw new InvalidOperationException("Authority changed transaction.");
        if (observation?.ReadinessContext is null || observation.AuthorizationVersion != scope.Version.Value) return null;
        var readiness = observation.ReadinessContext;
        if (readiness.ProjectId != scope.ProjectId || readiness.AuthenticatedUserId != scope.ActorId ||
            readiness.CurrentRequirements is null || M5RequirementsEvidenceBinding.ComputeSnapshotDigest(readiness.CurrentRequirements) !=
                M5RequirementsEvidenceBinding.ComputeSnapshotDigest(current.Snapshot)) return null;
        // External confirmation observations are never used as proof. Readiness service in the gate validates the remaining dependencies.
        return observation with { Confirmation = confirmation.Observation, ReadinessContext = readiness with { CurrentRequirements = current.Snapshot } };
    }
}
