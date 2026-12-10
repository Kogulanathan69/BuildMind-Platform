using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;
using BuildMind.Application.Abstractions;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;


/// <summary>Canonical migrated-table adapter. Caller retains the ReadCommitted transaction.
/// Customer confirmation eligibility must be established by the calling application service.
/// </summary>
internal sealed class M5CanonicalConfirmationRepository(BuildMindDbContext context, ICurrentUser currentUser)
{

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
        if (!currentUser.IsAuthenticated || currentUser.UserId != scope.ActorId ||
            currentUser.SessionVersion != session || session <= 0 || !await new ProjectMutationAuthorization(context).LockAndCheckAsync(scope.ProjectId, scope.ActorId, scope.Version.Value, token))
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
        var project = scope.ProjectId; var revision = revisionId; var actor = scope.ActorId;
        var id = confirmationId; var op = operationId;
        async Task<ConfirmationRow?> ReadRow() => (await context.Database.SqlQuery<ConfirmationRow>($"""
            SELECT confirmation_id AS ConfirmationId, revision_number AS RevisionNumber, snapshot_sha256 AS SnapshotSha256,
              confirmed_actor_id AS ConfirmedActorId, confirmed_auth_version AS ConfirmedAuthVersion,
              confirmed_at_utc AS ConfirmedAtUtc, revoked_at_utc AS RevokedAtUtc,
              revoked_actor_id AS RevokedActorId, revoke_operation_id AS RevokeOperationId
            FROM requirement_confirmations WHERE project_id = {project} AND revision_id = {revision} FOR UPDATE
            """).ToListAsync(token)).SingleOrDefault();
        var row = await ReadRow();
        if (row is null && action == 1)
        {
            var count = await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO requirement_confirmations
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
                UPDATE requirement_confirmations SET revoked_at_utc = UTC_TIMESTAMP(6),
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
