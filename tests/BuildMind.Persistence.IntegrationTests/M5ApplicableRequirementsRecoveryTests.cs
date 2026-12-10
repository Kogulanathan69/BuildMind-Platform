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

public sealed class M5ApplicableRequirementsRecoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AR01_requires_caller_owned_transaction()
    {
        await using var db = await CreateAsync();
        await using var context = Context(db);
        var candidate = new M5ApplicableRequirementsCandidate(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => candidate.VerifyAsync(
            Scope(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid(), default));
    }

    [Fact]
    public async Task AR02_current_snapshot_then_historical_revision_is_stale()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);
        var found = await ObserveAsync(db, Scope(project, actor), first.Id);
        Assert.Equal(M5ApplicableRequirementsStatus.Current, found.Status);
        Assert.NotNull(found.Snapshot);
        Assert.Equal(first.Id, found.Snapshot!.Id);
        Assert.Equal(first.ProjectId, found.Snapshot.ProjectId);
        Assert.Equal(first.RevisionNumber, found.Snapshot.RevisionNumber);
        Assert.Equal(first.CatalogueVersion, found.Snapshot.CatalogueVersion);
        Assert.Equal(first.Content.GroundFloorRooms, found.Snapshot.Content.GroundFloorRooms);
        var second = Revision(project, 2);
        await SaveAsync(db, actor, first.Id, second);
        var stale = await ObserveAsync(db, Scope(project, actor), first.Id);
        Assert.Equal(M5ApplicableRequirementsStatus.Stale, stale.Status);
        Assert.Null(stale.Snapshot);
        Assert.Equal(second.Id, (await ObserveAsync(db, Scope(project, actor), second.Id)).Snapshot!.Id);
    }

    [Fact]
    public async Task AR03_missing_and_unauthorized_never_disclose_snapshot()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var revision = Revision(project, 1);
        var absent = await ObserveAsync(db, Scope(project, actor), revision.Id);
        Assert.Equal(M5ApplicableRequirementsStatus.Missing, absent.Status);
        Assert.Null(absent.Snapshot);
        await SaveAsync(db, actor, null, revision);
        foreach (var denied in new[] { Scope(project, Guid.NewGuid()), Scope(project, actor, 2), Scope(Guid.NewGuid(), actor) })
        {
            var result = await ObserveAsync(db, denied, revision.Id);
            Assert.Equal(M5ApplicableRequirementsStatus.Denied, result.Status);
            Assert.Null(result.Snapshot);
        }
    }

    [Fact]
    public async Task AR04_transfer_revokes_prior_owner_and_version()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var (_, nextActor) = await SeedAsync(db);
        var revision = Revision(project, 1);
        await SaveAsync(db, actor, null, revision);
        await using (var change = Context(db))
            Assert.Equal(1, await change.Set<ProjectRecord>().Where(p => p.Id == project).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.OwnerId, nextActor).SetProperty(p => p.AuthorizationVersion, p => p.AuthorizationVersion + 1)));
        Assert.Equal(M5ApplicableRequirementsStatus.Denied, (await ObserveAsync(db, Scope(project, actor), revision.Id)).Status);
        Assert.Equal(M5ApplicableRequirementsStatus.Denied, (await ObserveAsync(db, Scope(project, nextActor), revision.Id)).Status);
        Assert.Equal(revision.Id, (await ObserveAsync(db, Scope(project, nextActor, 2), revision.Id)).Snapshot!.Id);
    }

    [Fact]
    public async Task AR05_project_and_head_remain_locked_until_caller_transaction_ends()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);
        var first = Revision(project, 1);
        await SaveAsync(db, actor, null, first);
        await using var context = Context(db);
        await using (var tx = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var result = await new M5ApplicableRequirementsCandidate(context).VerifyAsync(Scope(project, actor), first.Id, default);
            Assert.Equal(M5ApplicableRequirementsStatus.Current, result.Status);
            await using (var probe = Context(db))
            await using (var probeTx = await probe.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var ex = await Assert.ThrowsAsync<MySqlException>(() => probe.Database.SqlQuery<long>($"""
                    SELECT authorization_version AS `Value` FROM projects WHERE id = {project} FOR UPDATE NOWAIT
                    """).ToListAsync());
                Assert.Equal(3572, ex.Number);
                await probeTx.RollbackAsync();
            }
            await using (var probe = Context(db))
            await using (var probeTx = await probe.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var ex = await Assert.ThrowsAsync<MySqlException>(() => probe.Database.SqlQuery<long>($"""
                    SELECT current_revision_number AS `Value` FROM project_requirement_heads WHERE project_id = {project} FOR UPDATE NOWAIT
                    """).ToListAsync());
                Assert.Equal(3572, ex.Number);
                await probeTx.RollbackAsync();
            }
            await tx.RollbackAsync();
        }
        var second = Revision(project, 2);
        await SaveAsync(db, actor, first.Id, second);
        Assert.Equal(second.Id, (await ObserveAsync(db, Scope(project, actor), second.Id)).Snapshot!.Id);
    }

    [Fact]
    public async Task AR06_cancellation_is_not_converted_to_absence_or_denial()
    {
        await using var db = await CreateAsync();
        await using var context = Context(db);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new M5ApplicableRequirementsCandidate(context)
            .VerifyAsync(Scope(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid(), cancellation.Token));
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
    private static async Task<M5ApplicableRequirementsResult> ObserveAsync(DisposableMySqlDatabase db, ProjectAuthorizationSnapshot scope, Guid expected)
    {
        await using var c = Context(db);
        await using var tx = await c.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var result = await new M5ApplicableRequirementsCandidate(c).VerifyAsync(scope, expected, default);
        await tx.RollbackAsync(); return result;
    }
}
