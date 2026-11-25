using System.Data.Common;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BuildMind.Persistence.IntegrationTests;

// Real disposable MySQL. C01-15/16 deliberately inject a fault at the EF transaction boundary;
// the database writes and fresh-connection reconciliation are real, not a network-failure simulation claim.
public sealed class M5C01DurableReceiptLiveTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task C01_04_matching_duplicate_returns_original_revision_after_context_restart()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, command.Revision.Id, await Execute(db, command));
        AssertOutcome(M5C01OutcomeKind.ConfirmedReplay, command.Revision.Id, await Execute(db, command));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task C01_05_conflicting_operation_payload_does_not_write()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, command.Revision.Id, await Execute(db, command));
        var changed = Make(command.Authority, command.OperationId, command.Revision.Id, 3);
        AssertOutcome(M5C01OutcomeKind.FingerprintConflict, null, await Execute(db, changed));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task C01_06_regenerated_metadata_conflicts_under_existing_draft_profile()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, command.Revision.Id, await Execute(db, command));
        var regenerated = Make(command.Authority, command.OperationId, Guid.NewGuid());
        Assert.NotEqual(command.Fingerprint, regenerated.Fingerprint);
        AssertOutcome(M5C01OutcomeKind.FingerprintConflict, null, await Execute(db, regenerated));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task C01_10_cross_project_operation_reuse_is_denied()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        var second = await SeedCommandAsync(db, first.OperationId);
        AssertOutcome(M5C01OutcomeKind.Saved, first.Revision.Id, await Execute(db, first));
        AssertOutcome(M5C01OutcomeKind.AccessDenied, null, await Execute(db, second));
        AssertOutcome(M5C01OutcomeKind.AccessDenied, null, await Reconcile(db, second));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task C01_14_real_project_lock_timeout_does_not_mutate()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        await using var locker = Context(db);
        await using var held = await locker.Database.BeginTransactionAsync();
        Assert.True(await new ProjectMutationAuthorization(locker).LockAndCheckAsync(
            command.Authority.ProjectId, command.Authority.ActorId, 1, default));
        await using var writer = Context(db);
        await writer.Database.OpenConnectionAsync();
        await writer.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 1");
        var result = await Port(writer, command.Authority.ActorId).ExecuteAuthorizedOnceAsync(command, default);
        AssertOutcome(M5C01OutcomeKind.DependencyTimeout, null, result);
        await held.RollbackAsync();
        await AssertCounts(db, 0, 0, 0);
    }

    [Fact]
    public async Task C01_15_post_commit_fault_reconciles_to_real_durable_receipt()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.CommitOutcomeUnknown, null, await Execute(db, command, new LostCommitAcknowledgement()));
        await AssertCounts(db, 1, 1, 1);
        AssertOutcome(M5C01OutcomeKind.ConfirmedReplay, command.Revision.Id, await Reconcile(db, command));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task C01_16_missing_or_uncommitted_operation_never_fabricates_saved_receipt()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.CommitOutcomeUnknown, null, await Reconcile(db, command));
        AssertOutcome(M5C01OutcomeKind.CommitOutcomeUnknown, null, await Execute(db, command, new BeforeCommitFault()));
        await AssertCounts(db, 0, 0, 0);
        AssertOutcome(M5C01OutcomeKind.CommitOutcomeUnknown, null, await Reconcile(db, command));
        await AssertCounts(db, 0, 0, 0);
    }

    [Fact]
    public async Task C01_17_revocation_before_reconciliation_denies_old_actor_and_new_owner()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, command.Revision.Id, await Execute(db, command));
        var other = await SeedCommandAsync(db);
        await using (var change = Context(db))
        {
            Assert.Equal(1, await change.Set<ProjectRecord>().Where(p => p.Id == command.Authority.ProjectId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.OwnerId, other.Authority.ActorId)
                    .SetProperty(p => p.AuthorizationVersion, p => p.AuthorizationVersion + 1)));
        }
        AssertOutcome(M5C01OutcomeKind.AccessDenied, null, await Reconcile(db, command));
        AssertOutcome(M5C01OutcomeKind.AccessDenied, null, await Reconcile(db, command, other.Authority.ActorId));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task C01_18_concurrent_replay_and_cross_actor_reconciliation_are_isolated()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<M5C01Outcome> Compete() { await start.Task; return await Execute(db, command); }
        var a = Compete(); var b = Compete(); start.SetResult();
        var results = await Task.WhenAll(a, b);
        Assert.Single(results, r => r.Kind == M5C01OutcomeKind.Saved);
        Assert.Single(results, r => r.Kind == M5C01OutcomeKind.ConfirmedReplay);
        Assert.All(results, r => Assert.Equal(command.Revision.Id, r.SavedRevisionId));
        AssertOutcome(M5C01OutcomeKind.AccessDenied, null, await Reconcile(db, command, Guid.NewGuid()));
        AssertOutcome(M5C01OutcomeKind.ConfirmedReplay, command.Revision.Id, await Reconcile(db, command));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task Receipt_path_rollback_after_revision_insert_removes_every_row()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        await Assert.ThrowsAsync<DbUpdateException>(() => Execute(db, command, new AfterInsertFault()));
        await AssertCounts(db, 0, 0, 0);
        AssertOutcome(M5C01OutcomeKind.CommitOutcomeUnknown, null, await Reconcile(db, command));
    }

    [Fact]
    public async Task Receipt_path_stale_authorization_version_blocks_reconciliation_and_write()
    {
        await using var db = await SchemaAsync();
        var command = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, command.Revision.Id, await Execute(db, command));
        await using (var change = Context(db))
        {
            Assert.Equal(2, await new ProjectAuthorizationVersionStore(change)
                .TryIncrementAsync(command.Authority.ProjectId, 1, default));
        }
        AssertOutcome(M5C01OutcomeKind.AccessDenied, null, await Execute(db, command));
        AssertOutcome(M5C01OutcomeKind.AuthorizationChanged, null, await Reconcile(db, command));
        await AssertCounts(db, 1, 1, 1);
    }

    [Fact]
    public async Task Receipt_path_two_distinct_operations_on_same_head_have_one_winner()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        var second = Make(first.Authority, Guid.NewGuid(), Guid.NewGuid());
        var results = await Task.WhenAll(Execute(db, first), Execute(db, second));
        Assert.Single(results, r => r.Kind == M5C01OutcomeKind.Saved);
        Assert.Null(Assert.Single(results, r => r.Kind == M5C01OutcomeKind.RequirementRevisionConflict).SavedRevisionId);
        await AssertCounts(db, 1, 1, 1);
    }

    // STEP66A: canonical revision/head + isolated receipt compatibility, not canonical receipt approval.
    [Fact]
    public async Task Step66A_01_committed_head_visible_to_M3_and_previous_receipt_not_current_head()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        Assert.Equal(M3LockedRequirementsHeadStatus.Missing, await ReadM3Head(db, first, first.Revision.Id));
        AssertOutcome(M5C01OutcomeKind.Saved, first.Revision.Id, await Execute(db, first));
        Assert.Equal(M3LockedRequirementsHeadStatus.Matches, await ReadM3Head(db, first, first.Revision.Id));
        var second = Next66(first);
        AssertOutcome(M5C01OutcomeKind.Saved, second.Revision.Id, await Execute(db, second));
        Assert.Equal(M3LockedRequirementsHeadStatus.Stale, await ReadM3Head(db, first, first.Revision.Id));
        Assert.Equal(M3LockedRequirementsHeadStatus.Matches, await ReadM3Head(db, second, second.Revision.Id));
        AssertOutcome(M5C01OutcomeKind.ConfirmedReplay, first.Revision.Id, await Reconcile(db, first));
        await AssertCounts(db, 2, 1, 2);
    }

    [Fact]
    public async Task Step66A_02_rollback_preserves_existing_head_history_and_receipt()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, first.Revision.Id, await Execute(db, first));
        var second = Next66(first);
        await Assert.ThrowsAsync<DbUpdateException>(() => Execute(db, second, new AfterInsertFault()));
        await AssertCounts(db, 1, 1, 1);
        Assert.Equal(M3LockedRequirementsHeadStatus.Matches, await ReadM3Head(db, first, first.Revision.Id));
        Assert.Equal(M3LockedRequirementsHeadStatus.Stale, await ReadM3Head(db, second, second.Revision.Id));
        AssertOutcome(M5C01OutcomeKind.CommitOutcomeUnknown, null, await Reconcile(db, second));
    }

    [Fact]
    public async Task Step66A_03_M3_project_and_head_lock_precedes_M5_write()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, first.Revision.Id, await Execute(db, first));
        var second = Next66(first);
        await using (var reader = Context(db))
        await using (var held = await reader.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted))
        {
            Assert.True(await new ProjectMutationAuthorization(reader).LockAndCheckAsync(first.Authority.ProjectId, first.Authority.ActorId, 1, default));
            Assert.Equal(M3LockedRequirementsHeadStatus.Matches, await new M3LockedRequirementsHeadGuard(reader).CheckAsync(first.Authority.ProjectId, first.Revision.Id, default));
            await using var writer = Context(db);
            await writer.Database.OpenConnectionAsync();
            await writer.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 1");
            AssertOutcome(M5C01OutcomeKind.DependencyTimeout, null, await Port(writer, first.Authority.ActorId).ExecuteAuthorizedOnceAsync(second, default));
            await held.RollbackAsync();
        }
        await AssertCounts(db, 1, 1, 1);
        // Deliberate new invocation after known timeout; never retry an uncertain commit.
        AssertOutcome(M5C01OutcomeKind.Saved, second.Revision.Id, await Execute(db, second));
        Assert.Equal(M3LockedRequirementsHeadStatus.Matches, await ReadM3Head(db, second, second.Revision.Id));
        await AssertCounts(db, 2, 1, 2);
    }

    [Fact]
    public async Task Step66A_04_M5_uncommitted_write_precedes_M3_protected_read()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, first.Revision.Id, await Execute(db, first));
        var second = Next66(first);
        var gate = new BeforeCommitGate66();
        var pending = Execute(db, second, gate);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await using var reader = Context(db);
            await reader.Database.OpenConnectionAsync();
            await reader.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 1");
            await using var held = await reader.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            var blocked = await Assert.ThrowsAsync<MySql.Data.MySqlClient.MySqlException>(async () =>
            {
                await new ProjectMutationAuthorization(reader).LockAndCheckAsync(first.Authority.ProjectId, first.Authority.ActorId, 1, default);
            });
            Assert.Equal(1205, blocked.Number);
            await held.RollbackAsync();
        }
        finally
        {
            gate.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(30));
        }
        AssertOutcome(M5C01OutcomeKind.Saved, second.Revision.Id, await pending);
        Assert.Equal(M3LockedRequirementsHeadStatus.Stale, await ReadM3Head(db, first, first.Revision.Id));
        Assert.Equal(M3LockedRequirementsHeadStatus.Matches, await ReadM3Head(db, second, second.Revision.Id));
        await AssertCounts(db, 2, 1, 2);
    }

    [Fact]
    public async Task Step66A_05_command_bound_reconciliation_rejects_substituted_existing_revision()
    {
        await using var db = await SchemaAsync();
        var first = await SeedCommandAsync(db);
        AssertOutcome(M5C01OutcomeKind.Saved, first.Revision.Id, await Execute(db, first));
        var second = Next66(first);
        AssertOutcome(M5C01OutcomeKind.Saved, second.Revision.Id, await Execute(db, second));
        await using (var tamper = Context(db))
        {
            Assert.Equal(1, await tamper.Database.ExecuteSqlInterpolatedAsync($"UPDATE m5_isolated_requirement_receipts SET revision_key={second.Revision.Id.ToString("N")} WHERE operation_key={first.OperationId.ToString("N")}"));
        }
        await using var read = Context(db);
        var adapter = new M5C01IsolatedM4Adapter(Port(read, first.Authority.ActorId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.ReconcileVerifiedAsync(first, default));
        await AssertCounts(db, 2, 1, 2);
    }

    private static M5C01PreparedCommand Next66(M5C01PreparedCommand first) =>
        new(first.Authority, Guid.NewGuid(), first.Revision.Id,
            new RequirementRevision(Guid.NewGuid(), first.Authority.ProjectId, 2, "requirements-v1", "catalogue-2026.11",
                new RequirementContent(3, [new RoomCount("bedroom", 3), new RoomCount("kitchen", 1)],
                    relationships: [new RoomRelationshipPreference("kitchen", "bedroom", "not-adjacent")]), Now.AddMinutes(1)));

    private static async Task<M3LockedRequirementsHeadStatus> ReadM3Head(DisposableMySqlDatabase db, M5C01PreparedCommand command, Guid expected)
    {
        await using var context = Context(db);
        var runner = new TransactionRunner(new DbContextTransactionSource(context));
        return await runner.ExecuteAsync(async ct =>
        {
            Assert.True(await new ProjectMutationAuthorization(context).LockAndCheckAsync(command.Authority.ProjectId, command.Authority.ActorId, command.Authority.Version.Value, ct));
            return await new M3LockedRequirementsHeadGuard(context).CheckAsync(command.Authority.ProjectId, expected, ct);
        }, default);
    }

    private sealed class BeforeCommitGate66 : DbTransactionInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(35), cancellationToken);
            return result;
        }
    }


    private static void AssertOutcome(M5C01OutcomeKind kind, Guid? id, M5C01Outcome result)
    { Assert.Equal(kind, result.Kind); Assert.Equal(id, result.SavedRevisionId); }

    private static async Task AssertCounts(DisposableMySqlDatabase db, int revisions, int heads, int receipts)
    {
        await using var context = Context(db);
        Assert.Equal(revisions, await context.Set<RequirementRevisionRecord>().CountAsync());
        Assert.Equal(heads, await context.Set<RequirementHeadRecord>().CountAsync());
        var counts = await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM m5_isolated_requirement_receipts").ToListAsync();
        Assert.Equal((long)receipts, Assert.Single(counts));
    }

    private static async Task<M5C01PreparedCommand> SeedCommandAsync(DisposableMySqlDatabase db, Guid? operation = null)
    {
        await using var context = Context(db);
        var actor = Guid.NewGuid(); var project = Guid.NewGuid(); var email = $"{actor:N}@example.invalid";
        context.Add(new UserRecord { Id = actor, Email = email, NormalizedEmail = email.ToUpperInvariant(),
            PasswordHash = "synthetic-hash", IsActive = true, CreatedAtUtc = Now });
        context.Add(new ProjectRecord { Id = project, OwnerId = actor, Name = "synthetic project", Status = "Created",
            Revision = 1, AuthorizationVersion = 1, CreatedAtUtc = Now });
        await context.SaveChangesAsync();
        return Make(new ProjectAuthorizationSnapshot(project, actor, new AuthorizationVersion(1)), operation ?? Guid.NewGuid(), Guid.NewGuid());
    }

    private static M5C01PreparedCommand Make(ProjectAuthorizationSnapshot a, Guid operation, Guid revision, int floors = 2) =>
        new(a, operation, null, new RequirementRevision(revision, a.ProjectId, 1, "requirements-v1", "catalogue-2026.11",
            new RequirementContent(floors, [new RoomCount("bedroom", 3), new RoomCount("kitchen", 1)],
                relationships: [new RoomRelationshipPreference("kitchen", "bedroom", "not-adjacent")]), Now));

    private static async Task<M5C01Outcome> Execute(DisposableMySqlDatabase db, M5C01PreparedCommand command, IInterceptor? fault = null)
    {
        await using var context = Context(db, fault);
        return await Port(context, command.Authority.ActorId).ExecuteAuthorizedOnceAsync(command, default);
    }
    private static async Task<M5C01Outcome> Reconcile(DisposableMySqlDatabase db, M5C01PreparedCommand command, Guid? actor = null)
    {
        await using var context = Context(db);
        return await Port(context, actor ?? command.Authority.ActorId).ReconcileAuthorizedReadOnlyAsync(
            command.Authority.ProjectId, command.OperationId, command.Fingerprint, default);
    }
    private static M5C01IsolatedMySqlAtomicPort Port(BuildMindDbContext context, Guid actor) =>
        new(context, new TransactionRunner(new DbContextTransactionSource(context)), new TestUser(actor));
    private static BuildMindDbContext Context(DisposableMySqlDatabase db, IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(builder, new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(db.ConnectionString) { Pooling = false }.ConnectionString, 30);
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return new BuildMindDbContext(builder.Options);
    }
    private static async Task<DisposableMySqlDatabase> SchemaAsync()
    {
        var db = await DisposableMySqlDatabase.CreateAsync();
        try
        {
            await using var context = Context(db);
            await context.Database.MigrateAsync();
            await context.Database.ExecuteSqlRawAsync(M5C01IsolatedReceiptSchema.CreateSql);
            return db;
        }
        catch { await db.DisposeAsync(); throw; }
    }
    private sealed class TestUser(Guid actor) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => actor;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public Guid GetRequiredUserId() => actor;
    }
    private sealed class LostCommitAcknowledgement : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => throw new IOException("Synthetic lost acknowledgement after real commit.");
    }
    private sealed class BeforeCommitFault : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            throw new IOException("Synthetic pre-commit fault; no commit dispatched by interceptor.");
    }
    private sealed class AfterInsertFault : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default) => throw new DbUpdateException("Synthetic post-insert failure.");
    }
}
