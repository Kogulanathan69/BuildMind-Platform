using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5ConcurrentRequirementsWriterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CW01_two_authorized_writers_using_same_head_have_one_winner()
    {
        await using var db = await CreateAsync();

        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);

        var secondA = Revision(project, 2);
        var secondB = Revision(project, 2);

        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(45));

        var start = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<RequirementSaveStatus> Attempt(
            RequirementRevision proposed)
        {
            await using var context = Context(db);

            var repository = new RequirementRevisionRepository(
                context,
                new TransactionRunner(
                    new DbContextTransactionSource(context)));

            await start.Task.WaitAsync(timeout.Token);

            var outcome =
                await repository.TrySaveAuthorizedAtomicallyAsync(
                    actor,
                    1,
                    first.Id,
                    proposed,
                    timeout.Token);

            return outcome.Status;
        }

        var writerA = Attempt(secondA);
        var writerB = Attempt(secondB);

        start.SetResult(true);

        var outcomes = await Task.WhenAll(writerA, writerB)
            .WaitAsync(timeout.Token);

        Assert.Equal(1, outcomes.Count(
            x => x == RequirementSaveStatus.Saved));

        Assert.Equal(1, outcomes.Count(
            x => x == RequirementSaveStatus.RevisionConflict));

        var winner = outcomes[0] == RequirementSaveStatus.Saved
            ? secondA
            : secondB;

        var loser = winner.Id == secondA.Id
            ? secondB
            : secondA;

        await using var check = Context(db);

        await using var tx =
            await check.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted);

        var provider =
            new M5RequirementsRevisionProviderCandidate(check);

        var scope = Scope(project, actor);

        var current = await provider.GetCurrentAsync(
            scope, default);

        Assert.Equal(M5ApplicableRequirementsStatus.Current,
            current.Status);

        Assert.Equal(winner.Id, current.Snapshot!.Id);
        Assert.Equal(2L, current.Snapshot.RevisionNumber);

        var rejected = await provider.GetExactAsync(
            scope, loser.Id, default);

        Assert.Equal(M5ExactRequirementsStatus.Missing,
            rejected.Status);

        Assert.Null(rejected.Snapshot);

        var historical = await provider.GetExactAsync(
            scope, first.Id, default);

        Assert.Equal(M5ExactRequirementsStatus.Found,
            historical.Status);

        Assert.Equal(first.Id, historical.Snapshot!.Id);
        Assert.Equal(1L, historical.Snapshot.RevisionNumber);

        Assert.Equal(
            first.Content.GroundFloorRooms,
            historical.Snapshot.Content.GroundFloorRooms);

        var stale = await new M5ApplicableRequirementsCandidate(check)
            .VerifyAsync(scope, first.Id, default);

        Assert.Equal(M5ApplicableRequirementsStatus.Stale,
            stale.Status);

        Assert.Null(stale.Snapshot);

        await tx.RollbackAsync();
    }

    [Fact]
    public async Task CW02_real_writer_waits_for_reader_lock_then_old_revision_is_stale()
    {
        await using var db = await CreateAsync();

        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);

        var second = new RequirementRevision(
            Guid.NewGuid(),
            project,
            2,
            first.SchemaVersion,
            first.CatalogueVersion,
            new RequirementContent(
                2,
                [
                    new RoomCount("bedroom", 4),
                    new RoomCount("kitchen", 1)
                ]),
            Now);

        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(45));

        var scope = Scope(project, actor);

        await using var reader = Context(db);

        await using var readerTx =
            await reader.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted);

        var before =
            await new M5RequirementsRevisionProviderCandidate(reader)
                .GetCurrentAsync(scope, timeout.Token);

        Assert.Equal(M5ApplicableRequirementsStatus.Current,
            before.Status);

        Assert.Equal(first.Id, before.Snapshot!.Id);

        var observer = new ProjectLockObserver();

        var options = new DbContextOptionsBuilder<BuildMindDbContext>();

        MySqlContextOptions.Apply(
            options,
            db.ConnectionString,
            30);

        options.AddInterceptors(observer);

        await using var writer = new BuildMindDbContext(options.Options);

        var repository = new RequirementRevisionRepository(
            writer,
            new TransactionRunner(
                new DbContextTransactionSource(writer)));

        var pending =
            repository.TrySaveAuthorizedAtomicallyAsync(
                actor,
                1,
                first.Id,
                second,
                timeout.Token);

        bool commandObserved = false;
        bool writerWaited = false;

        try
        {
            var observed = await Task.WhenAny(
                observer.Observed.Task,
                pending,
                Task.Delay(TimeSpan.FromSeconds(10), timeout.Token));

            commandObserved = observed == observer.Observed.Task;

            if (commandObserved)
            {
                var whileLocked = await Task.WhenAny(
                    pending,
                    Task.Delay(500, timeout.Token));

                writerWaited = whileLocked != pending;
            }
        }
        finally
        {
            await readerTx.RollbackAsync();
        }

        var saved = await pending.WaitAsync(timeout.Token);

        Assert.True(commandObserved,
            "The actual writer project-lock SQL was not observed.");

        Assert.True(writerWaited,
            "The writer completed while the reader held its lock.");

        Assert.Equal(RequirementSaveStatus.Saved, saved.Status);

        await using var check = Context(db);

        await using var checkTx =
            await check.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted);

        var verifier = new M5ApplicableRequirementsCandidate(check);

        var stale = await verifier.VerifyAsync(
            scope, first.Id, default);

        Assert.Equal(M5ApplicableRequirementsStatus.Stale,
            stale.Status);

        Assert.Null(stale.Snapshot);

        var applicable = await verifier.VerifyAsync(
            scope, second.Id, default);

        Assert.Equal(M5ApplicableRequirementsStatus.Current,
            applicable.Status);

        Assert.Equal(second.Id, applicable.Snapshot!.Id);

        var provider = new M5RequirementsRevisionProviderCandidate(check);

        var historical = await provider.GetExactAsync(
            scope, first.Id, default);

        Assert.Equal(M5ExactRequirementsStatus.Found,
            historical.Status);

        Assert.Equal(
            3,
            historical.Snapshot!.Content.GroundFloorRooms
                .Single(r => r.RoomType == "bedroom").Count);

        Assert.Equal(
            4,
            applicable.Snapshot.Content.GroundFloorRooms
                .Single(r => r.RoomType == "bedroom").Count);

        await checkTx.RollbackAsync();
    }

    private sealed class ProjectLockObserver : DbCommandInterceptor
    {
        internal TaskCompletionSource<bool> Observed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            Observe(command);
            return base.ReaderExecutingAsync(
                command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>>
            NonQueryExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Observe(command);
            return base.NonQueryExecutingAsync(
                command, eventData, result, cancellationToken);
        }

        private void Observe(DbCommand command)
        {
            if ((command.CommandText.Contains("users", StringComparison.OrdinalIgnoreCase) ||
                 command.CommandText.Contains("projects", StringComparison.OrdinalIgnoreCase)) &&
                command.CommandText.Contains(
                    "FOR UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                Observed.TrySetResult(true);
            }
        }
    }

    private static ProjectAuthorizationSnapshot Scope(Guid project, Guid actor, long version = 1) => new(project, actor, new AuthorizationVersion(version));
    private static RequirementRevision Revision(Guid project, long number) => new(Guid.NewGuid(), project, number,
        "requirements-v1", "synthetic-recovery-v1", new RequirementContent(2, [new RoomCount("bedroom", 3), new RoomCount("kitchen", 1)]), Now);
    private static BuildMindDbContext Context(DisposableMySqlDatabase db)
    {
        var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(builder, db.ConnectionString, 30);
        return new(builder.Options);
    }
    private static async Task<DisposableMySqlDatabase> CreateAsync()
    {
        var db = await DisposableMySqlDatabase.CreateAsync();
        try { await using var context = Context(db); await context.Database.MigrateAsync(); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    private static async Task<(Guid Project, Guid Actor)> SeedAsync(DisposableMySqlDatabase db)
    {
        await using var c = Context(db);
        var actor = Guid.NewGuid(); var project = Guid.NewGuid();
        var email = $"{actor:N}@example.invalid";
        c.AddRange(new UserRecord { Id = actor, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic", IsActive = true, CreatedAtUtc = Now },
            new ProjectRecord { Id = project, OwnerId = actor, Name = "synthetic recovery", Status = "Created", Revision = 1, CreatedAtUtc = Now });
        await c.SaveChangesAsync(); return (project, actor);
    }
    private static async Task SaveAsync(DisposableMySqlDatabase db, Guid actor, Guid? expected, RequirementRevision revision)
    {
        await using var c = Context(db);
        var repo = new RequirementRevisionRepository(c, new TransactionRunner(new DbContextTransactionSource(c)));
        Assert.Equal(RequirementSaveStatus.Saved, (await repo.TrySaveAuthorizedAtomicallyAsync(actor, 1, expected, revision, default)).Status);
    }
}
