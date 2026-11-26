using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal enum M5ApplicableRequirementsStatus { Denied, Missing, Stale, Current }

internal sealed record M5ApplicableRequirementsResult(
    M5ApplicableRequirementsStatus Status, RequirementRevision? Snapshot = null);

/// <summary>
/// M5 recovery candidate: observes the exact current immutable requirements snapshot under the
/// existing M4 project-first / M3 head-lock protocol. The trusted caller must establish M1
/// account/session authority and any earlier required locks before calling this method, and
/// retain the SAME transaction until its mutation completes. This is not a confirmation policy,
/// not an independently authorized public read, and not registered in DI.
/// </summary>
internal sealed class M5ApplicableRequirementsCandidate(BuildMindDbContext context)
{
    internal async Task<M5ApplicableRequirementsResult> VerifyAsync(
        ProjectAuthorizationSnapshot scope, Guid expectedRevisionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        if (expectedRevisionId == Guid.Empty)
            throw new ArgumentException("An exact expected revision is required.", nameof(expectedRevisionId));
        var transaction = context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Requirements verification requires the caller's transaction.");
        if (transaction.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Requirements verification requires ReadCommitted.");

        if (!await new ProjectMutationAuthorization(context).LockAndCheckAsync(
                scope.ProjectId, scope.ActorId, scope.Version.Value, cancellationToken))
            return new(M5ApplicableRequirementsStatus.Denied);

        var state = await new M3LockedRequirementsHeadGuard(context).CheckAsync(
            scope.ProjectId, expectedRevisionId, cancellationToken);
        if (state == M3LockedRequirementsHeadStatus.Missing)
            return new(M5ApplicableRequirementsStatus.Missing);
        if (state == M3LockedRequirementsHeadStatus.Stale)
            return new(M5ApplicableRequirementsStatus.Stale);
        if (state != M3LockedRequirementsHeadStatus.Matches)
            throw new InvalidDataException("Unexpected requirements head status.");

        // The project and head locks remain held. Never substitute a historical revision.
        var head = await context.Set<RequirementHeadRecord>().AsNoTracking()
            .SingleOrDefaultAsync(h => h.ProjectId == scope.ProjectId, cancellationToken);
        var record = await context.Set<RequirementRevisionRecord>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == scope.ProjectId && r.Id == expectedRevisionId, cancellationToken);
        if (head is null || head.CurrentRevisionId != expectedRevisionId || record is null ||
            head.CurrentRevisionNumber != record.RevisionNumber)
            throw new InvalidDataException("The locked requirements snapshot failed integrity verification.");
        var snapshot = RequirementRevisionMapper.ToDomain(record);
        return new(M5ApplicableRequirementsStatus.Current, snapshot);
    }
}
