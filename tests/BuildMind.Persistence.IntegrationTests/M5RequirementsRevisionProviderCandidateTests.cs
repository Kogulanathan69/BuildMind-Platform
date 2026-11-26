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

public sealed class M5RequirementsRevisionProviderCandidateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RP01_current_lookup_returns_new_head_not_historical_revision()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);
        var second = Revision(project, 2);
        await SaveAsync(db, actor, first.Id, second);
        await using var c = Context(db);
        await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var result = await new M5RequirementsRevisionProviderCandidate(c).GetCurrentAsync(Scope(project, actor), default);
        Assert.Equal(M5ApplicableRequirementsStatus.Current, result.Status);
        Assert.Equal(second.Id, result.Snapshot!.Id);
        Assert.Equal(project, result.Snapshot.ProjectId);
        Assert.Equal(2L, result.Snapshot.RevisionNumber);
        Assert.Equal(second.CatalogueVersion, result.Snapshot.CatalogueVersion);
        Assert.Equal(second.Content.GroundFloorRooms, result.Snapshot.Content.GroundFloorRooms);
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task RP02_exact_history_is_not_current_and_never_crosses_project()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var (otherProject, otherActor) = await SeedAsync(db);
        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);
        var second = Revision(project, 2);
        await SaveAsync(db, actor, first.Id, second);
        await using (var c = Context(db))
        await using (var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var p = new M5RequirementsRevisionProviderCandidate(c);
            var historical = await p.GetExactAsync(Scope(project, actor), first.Id, default);
            Assert.Equal(M5ExactRequirementsStatus.Found, historical.Status);
            Assert.Equal(first.Id, historical.Snapshot!.Id);
            Assert.Equal(1L, historical.Snapshot.RevisionNumber);
            Assert.Equal(second.Id, (await p.GetCurrentAsync(Scope(project, actor), default)).Snapshot!.Id);
            await tx.RollbackAsync();
        }
        await using (var c = Context(db))
        await using (var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var absent = await new M5RequirementsRevisionProviderCandidate(c).GetExactAsync(Scope(otherProject, otherActor), first.Id, default);
            Assert.Equal(M5ExactRequirementsStatus.Missing, absent.Status);
            Assert.Null(absent.Snapshot);
            await tx.RollbackAsync();
        }
    }

    [Fact]
    public async Task RP03_authorized_absence_and_denial_are_distinct_without_leakage()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        await using var c = Context(db);
        await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var p = new M5RequirementsRevisionProviderCandidate(c);
        var absent = await p.GetCurrentAsync(Scope(project, actor), default);
        Assert.Equal(M5ApplicableRequirementsStatus.Missing, absent.Status);
        Assert.Null(absent.Snapshot);
        foreach (var scope in new[] { Scope(project, Guid.NewGuid()), Scope(project, actor, 2) })
        {
            var denied = await p.GetCurrentAsync(scope, default);
            Assert.Equal(M5ApplicableRequirementsStatus.Denied, denied.Status);
            Assert.Null(denied.Snapshot);
            var exact = await p.GetExactAsync(scope, Guid.NewGuid(), default);
            Assert.Equal(M5ExactRequirementsStatus.Denied, exact.Status);
            Assert.Null(exact.Snapshot);
        }
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task RP04_requires_read_committed_caller_transaction()
    {
        await using var db = await CreateAsync();
        await using var c = Context(db);
        var p = new M5RequirementsRevisionProviderCandidate(c);
        var scope = Scope(Guid.NewGuid(), Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() => p.GetCurrentAsync(scope, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => p.GetExactAsync(scope, Guid.NewGuid(), default));
        await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await Assert.ThrowsAsync<InvalidOperationException>(() => p.GetCurrentAsync(scope, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => p.GetExactAsync(scope, Guid.NewGuid(), default));
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task RP05_current_provider_retains_head_lock_until_caller_ends_transaction()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);
        await using (var c = Context(db))
        await using (var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var result = await new M5RequirementsRevisionProviderCandidate(c).GetCurrentAsync(Scope(project, actor), default);
            Assert.Equal(first.Id, result.Snapshot!.Id);
            await using var probe = Context(db);
            await using var probeTx = await probe.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var ex = await Assert.ThrowsAsync<MySqlException>(() => probe.Database.SqlQuery<long>($"""
                SELECT current_revision_number AS `Value` FROM project_requirement_heads WHERE project_id = {project} FOR UPDATE NOWAIT
                """).ToListAsync());
            Assert.Equal(3572, ex.Number);
            await probeTx.RollbackAsync();
            await tx.RollbackAsync();
        }
        var second = Revision(project, 2);
        await SaveAsync(db, actor, first.Id, second);
        await using var after = Context(db);
        await using var afterTx = await after.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        Assert.Equal(second.Id, (await new M5RequirementsRevisionProviderCandidate(after).GetCurrentAsync(Scope(project, actor), default)).Snapshot!.Id);
        await afterTx.RollbackAsync();
    }

    [Fact]
    public async Task RP06_cancellation_remains_distinct_from_denial_or_missing()
    {
        await using var db = await CreateAsync();
        await using var c = Context(db);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        var p = new M5RequirementsRevisionProviderCandidate(c);
        var scope = Scope(Guid.NewGuid(), Guid.NewGuid());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.GetCurrentAsync(scope, cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.GetExactAsync(scope, Guid.NewGuid(), cancel.Token));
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
