using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

// Canonical-table implementation using the existing provisional C01 fingerprint contract.
// Activation requires cross-member profile and command-preparation agreement.
internal sealed class M5CanonicalAtomicRequirementsWriter(
    BuildMindDbContext context, TransactionRunner transactions, ICurrentUser currentUser)
    : IM5C01AuthoritativeAtomicPort
{
    public async Task<M5C01Outcome> ExecuteAuthorizedOnceAsync(M5C01PreparedCommand command, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command);
        token.ThrowIfCancellationRequested();
        var actor = TrustedActor();
        var a = command.Authority;
        if (actor is null || actor != a.ActorId) return new(M5C01OutcomeKind.AccessDenied);
        M5C01IsolatedReconciliationGuard.ValidateFingerprint(command.Fingerprint);
        var record = RequirementRevisionMapper.ToRecord(command.Revision);
        RequireCleanContext();
        return await RunAsync(async ct =>
        {
            if (!await new ProjectMutationAuthorization(context).LockAndCheckAsync(a.ProjectId, a.ActorId, a.Version.Value, ct))
                return new(M5C01OutcomeKind.AccessDenied);
            if (!await M5CanonicalSecurity.CheckSessionAsync(context, currentUser, a.ActorId, ct))
                return new(M5C01OutcomeKind.AccessDenied);
            var receipt = await ReadReceiptAsync(command.OperationId, ct);
            if (receipt is not null)
                return await ValidateReceiptAsync(receipt, a, command.Fingerprint, command.Revision.Id, ct);

            var head = await context.Set<RequirementHeadRecord>().AsNoTracking()
                .SingleOrDefaultAsync(h => h.ProjectId == a.ProjectId, ct);
            if (head?.CurrentRevisionId != command.ExpectedRevisionId)
                return new(M5C01OutcomeKind.RequirementRevisionConflict);
            if (command.Revision.RevisionNumber != checked((head?.CurrentRevisionNumber ?? 0L) + 1))
                return new(M5C01OutcomeKind.IntegrityFailure);

            // Global operation reservation, after project authorization and before feature writes.
            // A competing project can race for this key; duplicate reservation aborts the whole transaction.
            try
            {
                var inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO m5_requirement_mutation_receipts
                    (operation_key, project_key, actor_key, authorization_version, fingerprint, revision_key, fingerprint_profile)
                    VALUES ({Key(command.OperationId)}, {Key(a.ProjectId)}, {Key(a.ActorId)},
                            {a.Version.Value}, {command.Fingerprint}, {Key(command.Revision.Id)}, {M5C01PreparedCommand.FingerprintProfile})
                    """, ct);
                if (inserted != 1) throw new Reject(M5C01OutcomeKind.IntegrityFailure);
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                throw new Reject(M5C01OutcomeKind.AccessDenied);
            }

            context.Add(record);
            await context.SaveChangesAsync(ct);
            if (head is null)
            {
                context.Add(new RequirementHeadRecord
                {
                    ProjectId = a.ProjectId,
                    CurrentRevisionId = command.Revision.Id,
                    CurrentRevisionNumber = command.Revision.RevisionNumber
                });
                await context.SaveChangesAsync(ct);
            }
            else
            {
                var moved = await context.Set<RequirementHeadRecord>()
                    .Where(h => h.ProjectId == a.ProjectId && h.CurrentRevisionId == command.ExpectedRevisionId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(h => h.CurrentRevisionId, command.Revision.Id)
                        .SetProperty(h => h.CurrentRevisionNumber, command.Revision.RevisionNumber), ct);
                if (moved != 1) throw new Reject(M5C01OutcomeKind.RequirementRevisionConflict);
            }
            context.ChangeTracker.Clear();
            return new(M5C01OutcomeKind.Saved, command.Revision.Id);
        }, token);
    }

    public async Task<M5C01Outcome> ReconcileAuthorizedReadOnlyAsync(Guid projectId, Guid operationId,
        string fingerprint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || operationId == Guid.Empty) throw new ArgumentException("Valid operation scope required.");
        M5C01IsolatedReconciliationGuard.ValidateFingerprint(fingerprint);
        var actor = TrustedActor();
        if (actor is null) return new(M5C01OutcomeKind.AccessDenied);
        RequireCleanContext();
        // Preparation read is NOT the security boundary. Recheck under the project lock below.
        var fresh = await new ProjectAuthorizationReader(context).AuthorizeOwnerAsync(projectId, actor.Value, token);
        if (fresh.Status != ProjectAuthorizationStatus.Authorized || fresh.Snapshot is not { } a)
            return new(M5C01OutcomeKind.AccessDenied);
        return await RunAsync(async ct =>
        {
            if (!await new ProjectMutationAuthorization(context).LockAndCheckAsync(projectId, actor.Value, a.Version.Value, ct))
                return new(M5C01OutcomeKind.AccessDenied);
            if (!await M5CanonicalSecurity.CheckSessionAsync(context, currentUser, actor.Value, ct))
                return new(M5C01OutcomeKind.AccessDenied);
            var receipt = await ReadReceiptAsync(operationId, ct);
            // No receipt is not evidence that a previously submitted command was never dispatched.
            if (receipt is null) return new(M5C01OutcomeKind.CommitOutcomeUnknown);
            return await ValidateReceiptAsync(receipt, a, fingerprint, null, ct);
        }, token);
    }

    private async Task<M5C01Outcome> ValidateReceiptAsync(ReceiptRow row, ProjectAuthorizationSnapshot authority,
        string fingerprint, Guid? expectedSavedRevision, CancellationToken token)
    {
        if (row.ProjectKey != Key(authority.ProjectId) || row.ActorKey != Key(authority.ActorId))
            return new(M5C01OutcomeKind.AccessDenied);
        if (row.AuthorizationVersion != authority.Version.Value) return new(M5C01OutcomeKind.AuthorizationChanged);
        if (row.FingerprintProfile != M5C01PreparedCommand.FingerprintProfile) return new(M5C01OutcomeKind.IntegrityFailure);
        if (!string.Equals(row.Fingerprint, fingerprint, StringComparison.Ordinal)) return new(M5C01OutcomeKind.FingerprintConflict);
        if (!Guid.TryParseExact(row.RevisionKey, "N", out var revision) || revision == Guid.Empty ||
            (expectedSavedRevision is not null && expectedSavedRevision != revision))
            return new(M5C01OutcomeKind.IntegrityFailure);
        var saved = await context.Set<RequirementRevisionRecord>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == authority.ProjectId && r.Id == revision, token);
        if (saved is null) return new(M5C01OutcomeKind.IntegrityFailure);
        // Revalidate persisted snapshot structure before returning any revision identity.
        _ = RequirementRevisionMapper.ToDomain(saved);
        return new(M5C01OutcomeKind.ConfirmedReplay, revision);
    }

    private async Task<ReceiptRow?> ReadReceiptAsync(Guid operation, CancellationToken token)
    {
        var rows = await context.Database.SqlQuery<ReceiptRow>($"""
            SELECT project_key AS ProjectKey, actor_key AS ActorKey, authorization_version AS AuthorizationVersion,
                   fingerprint AS Fingerprint, revision_key AS RevisionKey, fingerprint_profile AS FingerprintProfile
            FROM m5_requirement_mutation_receipts WHERE operation_key = {Key(operation)} FOR UPDATE
            """).ToListAsync(token);
        return rows.SingleOrDefault();
    }

    private async Task<M5C01Outcome> RunAsync(Func<CancellationToken, Task<M5C01Outcome>> work, CancellationToken token)
    {
        try { return await transactions.ExecuteAsync(work, token); }
        catch (TransactionOutcomeUnknownException) { return new(M5C01OutcomeKind.CommitOutcomeUnknown); }
        catch (TransactionRollbackUncertainException) { return new(M5C01OutcomeKind.CommitOutcomeUnknown); }
        catch (Reject rejected) { return new(rejected.Kind); }
        catch (MySqlException ex) when (ex.Number == 1205) { return new(M5C01OutcomeKind.DependencyTimeout); }
        catch (MySqlException ex) when (ex.Number == 1213) { return new(M5C01OutcomeKind.DependencyUnavailable); }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: 1205 }) { return new(M5C01OutcomeKind.DependencyTimeout); }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: 1213 }) { return new(M5C01OutcomeKind.DependencyUnavailable); }
    }

    private Guid? TrustedActor()
    {
        if (!currentUser.IsAuthenticated || currentUser.SessionVersion is not > 0 || currentUser.UserId is not { } id || id == Guid.Empty) return null;
        return currentUser.GetRequiredUserId() == id ? id : null;
    }
    private void RequireCleanContext()
    {
        if (context.ChangeTracker.Entries().Any(e => e.State != EntityState.Unchanged && e.State != EntityState.Detached) ||
            context.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Canonical C01 requires a clean, non-ambient context.");
        context.ChangeTracker.Clear();
    }
    private static string Key(Guid id) => id.ToString("N");
    private sealed class Reject(M5C01OutcomeKind kind) : Exception { internal M5C01OutcomeKind Kind { get; } = kind; }
    private sealed class ReceiptRow
    {
        public string ProjectKey { get; set; } = "";
        public string ActorKey { get; set; } = "";
        public long AuthorizationVersion { get; set; }
        public string Fingerprint { get; set; } = "";
        public string RevisionKey { get; set; } = "";
        public string FingerprintProfile { get; set; } = "";
    }
}
