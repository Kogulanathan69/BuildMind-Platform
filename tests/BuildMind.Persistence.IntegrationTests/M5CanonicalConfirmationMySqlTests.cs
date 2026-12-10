using System.Data;
using BuildMind.Application.Abstractions;
using System.Data.Common;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using MySql.Data.MySqlClient;

namespace BuildMind.Persistence.IntegrationTests;

// Canonical schema adapter tests. No synthetic authority is registered in production.
public sealed partial class M5CanonicalConfirmationMySqlTests
{
    [Fact]
    public async Task PA02_two_confirms_for_one_revision_have_one_winner()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        async Task<M5ConfirmationResult> Attempt(Guid id)
        {
            await start.Task.WaitAsync(timeout.Token);
            return await Act(db, r => r.ConfirmAsync(f.Scope, 1, f.Revision.Id, id, timeout.Token), timeout.Token);
        }
        var one = Attempt(a); var two = Attempt(b); start.SetResult(true);
        var results = await Task.WhenAll(one, two).WaitAsync(timeout.Token);
        Assert.Single(results, x => x.Status == M5ConfirmationStatus.Confirmed);
        Assert.Single(results, x => x.Status == M5ConfirmationStatus.Conflict);
        var winner = results.Single(x => x.Status == M5ConfirmationStatus.Confirmed).Observation;
        Assert.NotNull(winner);
        Assert.Equal(winner, (await Read(db, f, timeout.Token)).Observation);
    }

    [Fact]
    public async Task PA03_reader_holds_confirmation_until_revoker_can_commit()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        var id = await Confirm(db, f);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var reader = Context(db);
        await using var held = await reader.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var before = await new M5CanonicalConfirmationRepository(reader, new TestUser(f.Scope.ActorId)).ReadAsync(f.Scope, 1, f.Revision.Id, token);
        Assert.Equal(M5ConfirmationStatus.Confirmed, before.Status);
        var observer = new ProjectLockObserver(); var op = Guid.NewGuid();
        var pending = Act(db, r => r.RevokeAsync(f.Scope, 1, f.Revision.Id, id, op, token), token, observer);
        var after = await WaitForLockThenRelease(pending, observer, held, token, false);
        Assert.Equal(M5ConfirmationStatus.Revoked, after.Status);
        var revoked = await Read(db, f, token);
        Assert.Equal(M5ConfirmationStatus.Revoked, revoked.Status);
        Assert.Null(revoked.Observation);
    }

    [Fact]
    public async Task PA04_revocation_commits_before_reader_observes_authority()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db); var id = await Confirm(db, f);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var writer = Context(db);
        await using var held = await writer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        Assert.Equal(M5ConfirmationStatus.Revoked, (await new M5CanonicalConfirmationRepository(writer, new TestUser(f.Scope.ActorId))
            .RevokeAsync(f.Scope, 1, f.Revision.Id, id, Guid.NewGuid(), token)).Status);
        var observer = new ProjectLockObserver();
        var pending = Act(db, r => r.ReadAsync(f.Scope, 1, f.Revision.Id, token), token, observer);
        var observed = await WaitForLockThenRelease(pending, observer, held, token, true);
        Assert.Equal(M5ConfirmationStatus.Revoked, observed.Status);
        Assert.Null(observed.Observation);
    }

    [Fact]
    public async Task PA05_confirmed_reader_blocks_real_requirements_writer_then_old_revision_is_stale()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db); await Confirm(db, f);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var reader = Context(db);
        await using var held = await reader.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        Assert.Equal(M5ConfirmationStatus.Confirmed, (await new M5CanonicalConfirmationRepository(reader, new TestUser(f.Scope.ActorId))
            .ReadAsync(f.Scope, 1, f.Revision.Id, token)).Status);
        var next = Revision(f.Scope.ProjectId, 2);
        var observer = new ProjectLockObserver();
        await using var writer = Context(db, observer);
        var repo = new RequirementRevisionRepository(writer, new TransactionRunner(new DbContextTransactionSource(writer)));
        var pending = repo.TrySaveAuthorizedAtomicallyAsync(f.Scope.ActorId, 1, f.Revision.Id, next, token);
        var saved = await WaitForLockThenRelease(pending, observer, held, token, false);
        Assert.Equal(RequirementSaveStatus.Saved, saved.Status);
        Assert.Equal(M5ConfirmationStatus.Stale, (await Read(db, f, token)).Status);
        var current = new Fixture(f.Scope, next);
        Assert.Equal(M5ConfirmationStatus.Missing, (await Read(db, current, token)).Status);
    }

    [Fact]
    public async Task PA06_new_revision_needs_new_confirmation_and_old_record_is_retained()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db); var id = await Confirm(db, f);
        Assert.Equal(M5ConfirmationStatus.Revoked, (await Act(db, r => r.RevokeAsync(f.Scope, 1,
            f.Revision.Id, id, Guid.NewGuid(), default), default)).Status);
        var next = Revision(f.Scope.ProjectId, 2);
        await using (var writer = Context(db))
        {
            var repo = new RequirementRevisionRepository(writer, new TransactionRunner(new DbContextTransactionSource(writer)));
            Assert.Equal(RequirementSaveStatus.Saved, (await repo.TrySaveAuthorizedAtomicallyAsync(
                f.Scope.ActorId, 1, f.Revision.Id, next, default)).Status);
        }
        Assert.Equal(M5ConfirmationStatus.Stale, (await Read(db, f, default)).Status);
        var current = new Fixture(f.Scope, next);
        Assert.Equal(M5ConfirmationStatus.Missing, (await Read(db, current, default)).Status);
        var newId = await Confirm(db, current);
        Assert.NotEqual(id, newId);
        Assert.Equal(newId, (await Read(db, current, default)).Observation!.ConfirmationId);
        await using var check = Context(db);
        var project = f.Scope.ProjectId.ToString("D"); var oldId = f.Revision.Id.ToString("D");
        var oldRows = await check.Database.SqlQuery<long>($"""
            SELECT COUNT(*) AS Value FROM requirement_confirmations
            WHERE project_id={project} AND revision_id={oldId} AND revoked_at_utc IS NOT NULL
            """).ToListAsync();
        Assert.Equal(1L, Assert.Single(oldRows));
    }

    [Fact]
    public async Task PA07_canonical_foreign_keys_reject_wrong_project_revision_and_actor()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        await using var c = Context(db);
        var other = Guid.NewGuid();
        c.Add(new ProjectRecord { Id = other, OwnerId = f.Scope.ActorId, Name = "other project", Status = "Created",
            Revision = 1, CreatedAtUtc = DateTimeOffset.UtcNow });
        await c.SaveChangesAsync();
        async Task Insert(Guid project, Guid revision, Guid actor)
        {
            await c.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO requirement_confirmations
                (project_id, revision_id, confirmation_id, revision_number, snapshot_sha256, confirmed_actor_id, confirmed_auth_version, confirmed_at_utc)
                VALUES ({project.ToString("D")}, {revision.ToString("D")}, {Guid.NewGuid().ToString("D")}, 1, {new string('A',64)}, {actor.ToString("D")}, 1, UTC_TIMESTAMP(6))
                """);
        }
        var wrongProject = await Assert.ThrowsAsync<MySqlException>(() => Insert(other, f.Revision.Id, f.Scope.ActorId));
        Assert.Equal(1452, wrongProject.Number);
        var missingRevision = await Assert.ThrowsAsync<MySqlException>(() => Insert(f.Scope.ProjectId, Guid.NewGuid(), f.Scope.ActorId));
        Assert.Equal(1452, missingRevision.Number);
        var missingActor = await Assert.ThrowsAsync<MySqlException>(() => Insert(f.Scope.ProjectId, f.Revision.Id, Guid.NewGuid()));
        Assert.Equal(1452, missingActor.Number);
        Assert.Equal(M5ConfirmationStatus.Missing, (await Read(db, f, default)).Status);
        await Confirm(db, f);
    }

    [Fact]
    public async Task PA09_two_revocations_with_different_operation_ids_have_one_winner()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db); var id = await Confirm(db, f);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        async Task<M5ConfirmationResult> Attempt(Guid op)
        {
            await start.Task.WaitAsync(token);
            return await Act(db, r => r.RevokeAsync(f.Scope, 1, f.Revision.Id, id, op, token), token);
        }
        var one = Attempt(a); var two = Attempt(b); start.SetResult(true);
        var results = await Task.WhenAll(one,two).WaitAsync(token);
        Assert.Single(results, x => x.Status == M5ConfirmationStatus.Revoked);
        Assert.Single(results, x => x.Status == M5ConfirmationStatus.Conflict);
        var winningOp = results[0].Status == M5ConfirmationStatus.Revoked ? a : b;
        var losingOp = winningOp == a ? b : a;
        Assert.Equal(M5ConfirmationStatus.Revoked, (await Attempt(winningOp)).Status);
        Assert.Equal(M5ConfirmationStatus.Conflict, (await Attempt(losingOp)).Status);
        Assert.Equal(M5ConfirmationStatus.Revoked, (await Read(db,f,token)).Status);
    }

    // The interceptor observes the actual SQL command, then checks a bounded waiting
    // window while the other transaction is held. This is not server lock telemetry.
    private static async Task<T> WaitForLockThenRelease<T>(Task<T> contender, ProjectLockObserver observer,
        IDbContextTransaction held, CancellationToken token, bool commit)
    {
        bool observed = false, waited = false;
        try
        {
            observed = await Task.WhenAny(observer.Observed.Task, contender, Task.Delay(TimeSpan.FromSeconds(10), token)) == observer.Observed.Task;
            if (observed) waited = await Task.WhenAny(contender, Task.Delay(500, token)) != contender;
        }
        finally
        {
            if (commit) await held.CommitAsync(); else await held.RollbackAsync();
        }
        var result = await contender.WaitAsync(token);
        Assert.True(observed, "Actual account-lock command not observed before release.");
        Assert.True(observer.ProjectObserved.Task.IsCompletedSuccessfully, "Actual project-lock command not observed after release.");
        Assert.True(waited, "Contender completed while transaction held the lock.");
        return result;
    }

    private sealed class ProjectLockObserver : DbCommandInterceptor
    {
        internal TaskCompletionSource<bool> Observed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> ProjectObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private void Observe(DbCommand command)
        {
            var sql = command.CommandText.Replace("`", "");
            if (!System.Text.RegularExpressions.Regex.IsMatch(sql, @"\bFOR\s+UPDATE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return;
            if (System.Text.RegularExpressions.Regex.IsMatch(sql, @"\bFROM\s+users\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                Observed.TrySetResult(true);
            if (System.Text.RegularExpressions.Regex.IsMatch(sql, @"\bFROM\s+projects\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                ProjectObserved.TrySetResult(true);
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Observe(command); return base.ReaderExecutingAsync(command,eventData,result,cancellationToken); }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { Observe(command); return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken); }
    }
    private sealed class TestUser(Guid id) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => id;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public long? SessionVersion => 1;
        public Guid GetRequiredUserId() => id;
    }

    [Fact]
    public async Task Canonical_confirmation_rejects_mismatched_trusted_actor()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var f = await SeedAsync(db);
        await using var c = Context(db);
        await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var repo = new M5CanonicalConfirmationRepository(c, new TestUser(Guid.NewGuid()));
        Assert.Equal(M5ConfirmationStatus.Denied, (await repo.ConfirmAsync(f.Scope, 1, f.Revision.Id, Guid.NewGuid(), default)).Status);
        await tx.RollbackAsync();
    }

    private sealed record Fixture(ProjectAuthorizationSnapshot Scope, RequirementRevision Revision);
    private static RequirementRevision Revision(Guid project, long number) => new(Guid.NewGuid(), project, number,
        "requirements-v1", "synthetic-lifecycle-v1", new RequirementContent(1, [new RoomCount("bedroom", 1)], designMethod: "METHOD"),
        DateTimeOffset.UtcNow.AddMinutes(-10));
    private static BuildMindDbContext Context(DisposableMySqlDatabase db, IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(builder, db.ConnectionString, 30);
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return new(builder.Options);
    }
    private static async Task<Fixture> SeedAsync(DisposableMySqlDatabase db)
    {
        await using var c = Context(db);
        await c.Database.MigrateAsync();
        var owner = Guid.NewGuid(); var project = Guid.NewGuid(); var email = $"{owner:N}@example.invalid";
        c.AddRange(new UserRecord { Id = owner, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic",
            IsActive = true, TokenVersion = 1, CreatedAtUtc = DateTimeOffset.UtcNow },
            new ProjectRecord { Id = project, OwnerId = owner, Name = "isolated lifecycle", Status = "Created", Revision = 1, CreatedAtUtc = DateTimeOffset.UtcNow });
        await c.SaveChangesAsync();
        var revision = Revision(project, 1);
        var repo = new RequirementRevisionRepository(c, new TransactionRunner(new DbContextTransactionSource(c)));
        Assert.Equal(RequirementSaveStatus.Saved, (await repo.TrySaveAuthorizedAtomicallyAsync(owner, 1, null, revision, default)).Status);
        return new(new(project, owner, new AuthorizationVersion(1)), revision);
    }
    private static async Task<M5ConfirmationResult> Act(DisposableMySqlDatabase db,
        Func<M5CanonicalConfirmationRepository, Task<M5ConfirmationResult>> operation, CancellationToken token,
        IInterceptor? observer = null)
    {
        await using var c = Context(db, observer);
        await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var result = await operation(new(c, new TestUser(await c.Set<ProjectRecord>().Select(p => p.OwnerId).Distinct().SingleAsync(token))));
        Assert.Same(tx, c.Database.CurrentTransaction);
        await tx.CommitAsync(token);
        return result;
    }
    private static Task<M5ConfirmationResult> Read(DisposableMySqlDatabase db, Fixture f, CancellationToken token) =>
        Act(db, r => r.ReadAsync(f.Scope, 1, f.Revision.Id, token), token);
    private static async Task<Guid> Confirm(DisposableMySqlDatabase db, Fixture f)
    {
        var id = Guid.NewGuid();
        var result = await Act(db, r => r.ConfirmAsync(f.Scope, 1, f.Revision.Id, id, default), default);
        Assert.Equal(M5ConfirmationStatus.Confirmed, result.Status);
        Assert.Equal(id, result.Observation!.ConfirmationId);
        return id;
    }
}
