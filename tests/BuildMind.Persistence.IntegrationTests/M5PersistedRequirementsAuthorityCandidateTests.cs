using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5PersistedRequirementsAuthorityCandidateTests
{
    [Theory]
    [InlineData(0)] // persisted confirmation / exact duplicate
    [InlineData(1)] // missing confirmation
    [InlineData(2)] // stale session
    [InlineData(3)] // wrong owner
    [InlineData(4)] // wrong authorization version
    [InlineData(5)] // conflicting confirmation ID
    [InlineData(6)] // revocation / exact replay / conflicting replay
    [InlineData(7)] // rollback confirmation
    [InlineData(8)] // stale revision after write
    [InlineData(9)] // wrong digest
    [InlineData(10)] // gate with actual persisted confirmation + synthetic external authority
    [InlineData(11)] // required confirmation absent; external fake ignored
    [InlineData(12)] // missing external readiness authority
    [InlineData(13)] // external eligibility false
    [InlineData(14)] // rollback revocation
    public async Task PA01_persisted_authority_scenarios(int scenario)
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.NewGuid(); var project = Guid.NewGuid(); var id = Guid.NewGuid(); var revocation = Guid.NewGuid();
        var revision = new RequirementRevision(Guid.NewGuid(), project, 1, "requirements-v1", "synthetic-persisted-v1",
            new RequirementContent(1, [new RoomCount("bedroom", 1)], designMethod: "METHOD"), now.AddMinutes(-10));
        await using (var setup = Context(db))
        {
            await setup.Database.MigrateAsync();
            // DDL is executed only in the unique disposable database created above.
            await setup.Database.ExecuteSqlRawAsync(M5PersistedConfirmationCandidate.ProposedSchema);
            var email = $"{owner:N}@example.invalid";
            setup.AddRange(new UserRecord { Id = owner, Email = email, NormalizedEmail = email.ToUpperInvariant(),
                PasswordHash = "synthetic", IsActive = true, TokenVersion = 1, CreatedAtUtc = now },
                new ProjectRecord { Id = project, OwnerId = owner, Name = "isolated confirmation", Status = "Created", Revision = 1, CreatedAtUtc = now });
            await setup.SaveChangesAsync();
            var repository = new RequirementRevisionRepository(setup, new TransactionRunner(new DbContextTransactionSource(setup)));
            Assert.Equal(RequirementSaveStatus.Saved, (await repository.TrySaveAuthorizedAtomicallyAsync(owner, 1, null, revision, default)).Status);
        }
        var scope = new ProjectAuthorizationSnapshot(project, owner, new AuthorizationVersion(1));
        async Task<M5ConfirmationResult> Act(Func<M5PersistedConfirmationCandidate, Task<M5ConfirmationResult>> callback, bool rollback = false)
        {
            await using var context = Context(db);
            await using var tx = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var result = await callback(new(context));
            Assert.Same(tx, context.Database.CurrentTransaction);
            if (rollback) await tx.RollbackAsync(); else await tx.CommitAsync();
            return result;
        }
        Task<M5ConfirmationResult> Read() => Act(r => r.ReadAsync(scope, 1, revision.Id, default));
        Task<M5ConfirmationResult> Confirm(bool rollback = false) => Act(r => r.ConfirmAsync(scope, 1, revision.Id, id, default), rollback);
        if (scenario == 1) { Assert.Equal(M5ConfirmationStatus.Missing, (await Read()).Status); return; }
        if (scenario is 2 or 3 or 4)
        {
            var invalid = new ProjectAuthorizationSnapshot(project, scenario == 3 ? Guid.NewGuid() : owner, new AuthorizationVersion(scenario == 4 ? 2 : 1));
            Assert.Equal(M5ConfirmationStatus.Denied, (await Act(r => r.ConfirmAsync(invalid, scenario == 2 ? 2 : 1, revision.Id, id, default))).Status);
            Assert.Equal(M5ConfirmationStatus.Missing, (await Read()).Status); return;
        }
        if (scenario == 7)
        {
            Assert.Equal(M5ConfirmationStatus.Confirmed, (await Confirm(true)).Status);
            Assert.Equal(M5ConfirmationStatus.Missing, (await Read()).Status); return;
        }
        if (scenario != 11)
        {
            var confirmed = await Confirm(); Assert.Equal(M5ConfirmationStatus.Confirmed, confirmed.Status);
            var persisted = await Read(); Assert.Equal(confirmed.Observation, persisted.Observation);
            Assert.Equal(id, persisted.Observation!.ConfirmationId);
            Assert.Equal(revision.Id, persisted.Observation.RequirementsRevisionId);
            Assert.Equal(confirmed.Observation, (await Confirm()).Observation);
        }
        if (scenario == 0) return;
        if (scenario == 5)
        {
            Assert.Equal(M5ConfirmationStatus.Conflict, (await Act(r => r.ConfirmAsync(scope, 1, revision.Id, Guid.NewGuid(), default))).Status); return;
        }
        if (scenario is 6 or 14)
        {
            Task<M5ConfirmationResult> Revoke(Guid op, bool rollback = false) => Act(r => r.RevokeAsync(scope, 1, revision.Id, id, op, default), rollback);
            Assert.Equal(M5ConfirmationStatus.Revoked, (await Revoke(revocation, scenario == 14)).Status);
            if (scenario == 14) { Assert.Equal(M5ConfirmationStatus.Confirmed, (await Read()).Status); return; }
            Assert.Equal(M5ConfirmationStatus.Revoked, (await Read()).Status);
            Assert.Equal(M5ConfirmationStatus.Revoked, (await Revoke(revocation)).Status);
            Assert.Equal(M5ConfirmationStatus.Conflict, (await Revoke(Guid.NewGuid())).Status);
            Assert.Equal(M5ConfirmationStatus.Conflict, (await Confirm()).Status); return;
        }
        if (scenario == 8)
        {
            await using var writer = Context(db);
            var next = new RequirementRevision(Guid.NewGuid(), project, 2, revision.SchemaVersion, revision.CatalogueVersion,
                new RequirementContent(1, [new RoomCount("bedroom", 2)], designMethod: "METHOD"), now.AddMinutes(-1));
            var repository = new RequirementRevisionRepository(writer, new TransactionRunner(new DbContextTransactionSource(writer)));
            Assert.Equal(RequirementSaveStatus.Saved, (await repository.TrySaveAuthorizedAtomicallyAsync(owner, 1, revision.Id, next, default)).Status);
            Assert.Equal(M5ConfirmationStatus.Stale, (await Read()).Status);
            Assert.Equal(M5ConfirmationStatus.Missing, (await Act(r => r.ReadAsync(scope, 1, next.Id, default))).Status); return;
        }
        if (scenario == 9)
        {
            await using var tamper = Context(db);
            var p = project.ToString("D"); var wrong = new string('Z',64);
            Assert.Equal(1, await tamper.Database.ExecuteSqlInterpolatedAsync($"UPDATE m5_requirements_confirmation_candidate SET snapshot_sha256={wrong} WHERE project_id={p}"));
            Assert.Equal(M5ConfirmationStatus.Conflict, (await Read()).Status); return;
        }
        await using var joint = Context(db);
        var request = new M5AuthorityRequest(Guid.NewGuid(), M5ConsumingOperation.FinalPlanConfirmation, revision.Id,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "synthetic-catalogue", revision.CatalogueVersion, new string('A',64));
        // Reuse the existing session-aware M3 boundary only as a test harness, not as a final confirmation endpoint.
        var boundary = new M3MutationTransactionBoundary(joint, new TransactionRunner(new DbContextTransactionSource(joint)));
        var mutation = AtomicMutationScope.Create(project, request.PlanId, request.OperationId, ProvisionalMutationOperation.FinalPlanConfirmation, owner, scope.Version);
        var result = await boundary.ExecuteCandidateTerminalAsync(mutation, 1, async token =>
        {
            var adapter = new M5PersistedRequirementsAuthorityCandidate(joint, 1, new FixtureDependencies(scenario));
            return await new M5JointRequirementsAuthorityCandidate(joint, adapter, TimeProvider.System).VerifyAsync(scope, request, token);
        }, default);
        Assert.Equal(scenario switch {10 => M5JointAuthorityStatus.AuthorityChecksMatch, 11 => M5JointAuthorityStatus.ConfirmationRequired,
            12 => M5JointAuthorityStatus.AuthorityUnavailable, 13 => M5JointAuthorityStatus.ReadinessRejected, _ => throw new ArgumentOutOfRangeException()}, result.Status);
        if (scenario == 10) { Assert.Equal(id, result.ConfirmationId); Assert.Equal(revision.Id, result.Snapshot!.RequirementsRevisionId); }
        else Assert.Null(result.Snapshot);
    }

    // Synthetic dependency fixture only; does not certify M6 or M4 authority.
    private sealed class FixtureDependencies(int scenario) : IM5PersistedAuthorityDependenciesCandidate
    {
        public Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope,
            M5AuthorityRequest request, RequirementRevision revision, M5ConfirmationObservation? confirmation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (scenario == 12) return Task.FromResult<M5AuthorityObservation?>(null);
            var binding = M5RequirementsEvidenceBinding.Capture(revision, scope.ProjectId, request.PlanId, request.CandidateId,
                scope.Version.Value, request.CatalogueIdentity, request.CatalogueVersion, request.GeometrySha256);
            var catalogue = new RequirementCatalogue(revision.CatalogueVersion, revision.SchemaVersion, new(1,2),
                [new("bedroom",new(1,3),true)], [], [], ["METHOD"], true);
            var readiness = new RequirementReadinessContext(scope.ProjectId, scope.ActorId, request.LandRevisionId, revision, catalogue, scenario != 13);
            var fake = new M5ConfirmationObservation(Guid.NewGuid(), scope.ProjectId, revision.Id, revision.RevisionNumber, binding.SnapshotSha256, DateTimeOffset.UtcNow);
            var policy = new M5ConfirmationPolicyObservation(request.OperationId, request.Operation, revision.Id, "synthetic-v1", M5ConfirmationRequirement.Required);
            var validation = new M5TrustedValidationObservation(Guid.NewGuid(), "synthetic", "fixture", "v1", request.OperationId, request.Operation,
                request.LandRevisionId, confirmation?.ConfirmationId, RequirementReadinessStatus.Ready, binding, true, DateTimeOffset.UtcNow);
            return Task.FromResult<M5AuthorityObservation?>(new(scope.Version.Value, request.CatalogueIdentity, readiness, fake, validation, policy));
        }
    }
    private static BuildMindDbContext Context(DisposableMySqlDatabase db)
    {
        var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(builder, db.ConnectionString, 30);
        return new(builder.Options);
    }
}
