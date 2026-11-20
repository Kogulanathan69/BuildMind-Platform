using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

/// <summary>
/// STEP 05 decision 4 on disposable MySQL 8.4: the authorization version is persisted and mapped, increments are an
/// atomic compare-and-set, metadata edits never touch it, and M3's port returns owner-only snapshots bound to it
/// (an older snapshot becomes stale after an increment).
/// </summary>
public sealed class ProjectAuthorizationLiveTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task P01_version_round_trips_and_metadata_updates_leave_it_unchanged()
    {
        await using var db = await SchemaAsync();
        var (ownerId, projectId) = await SeedAsync(db);

        await using (var context = Context(db))
        {
            var repository = new ProjectRepository(context);
            var project = (await repository.GetByIdAsync(projectId, default))!;
            Assert.Equal(1, project.AuthorizationVersion);
            Assert.True(await repository.UpdateAsync(project.WithUpdatedDetails("renamed", null, null, Now), ownerId, 1, default));
        }

        await using var check = Context(db);
        var row = await check.Set<ProjectRecord>().AsNoTracking().SingleAsync(p => p.Id == projectId);
        Assert.Equal(2, row.Revision);
        Assert.Equal(1, row.AuthorizationVersion);
    }

    [Fact]
    public async Task P02_concurrent_increments_with_the_same_expected_version_have_one_winner()
    {
        await using var db = await SchemaAsync();
        var (_, projectId) = await SeedAsync(db);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var context = Context(db);
            return await new ProjectAuthorizationVersionStore(context).TryIncrementAsync(projectId, 1, default);
        }));

        Assert.Single(results, r => r == 2);
        Assert.Equal(4, results.Count(r => r is null));
        await using var check = Context(db);
        Assert.Equal(2, (await check.Set<ProjectRecord>().AsNoTracking().SingleAsync(p => p.Id == projectId)).AuthorizationVersion);
        Assert.Null(await new ProjectAuthorizationVersionStore(check).TryIncrementAsync(Guid.NewGuid(), 1, default));
    }

    [Fact]
    public async Task P03_port_authorizes_only_the_owner_and_old_snapshots_become_stale()
    {
        await using var db = await SchemaAsync();
        var (ownerId, projectId) = await SeedAsync(db);
        var (otherId, _) = await SeedAsync(db);

        await using var context = Context(db);
        var port = new ProjectOwnerAuthorizationPort(context);

        var before = await port.AuthorizeOwnerAsync(projectId, ownerId, default);
        Assert.Equal(ProjectAuthorizationStatus.Authorized, before.Status);
        Assert.Equal(new AuthorizationVersion(1), before.Snapshot!.Version);
        Assert.Equal(ProjectAuthorizationStatus.Denied, (await port.AuthorizeOwnerAsync(projectId, otherId, default)).Status);
        Assert.Null((await port.AuthorizeOwnerAsync(projectId, otherId, default)).Snapshot);
        Assert.Equal(ProjectAuthorizationStatus.Denied, (await port.AuthorizeOwnerAsync(Guid.NewGuid(), ownerId, default)).Status);

        Assert.Equal(2, await new ProjectAuthorizationVersionStore(context).TryIncrementAsync(projectId, 1, default));

        var after = await port.AuthorizeOwnerAsync(projectId, ownerId, default);
        Assert.Equal(new AuthorizationVersion(2), after.Snapshot!.Version);
        Assert.NotEqual(before.Snapshot.Version, after.Snapshot.Version);   // M3 rejects mutations bound to `before`
    }

    private static BuildMindDbContext Context(DisposableMySqlDatabase db)
    {
        var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(builder, db.ConnectionString, 30);
        return new BuildMindDbContext(builder.Options);
    }

    private static async Task<DisposableMySqlDatabase> SchemaAsync()
    {
        var db = await DisposableMySqlDatabase.CreateAsync();
        try
        {
            await using var context = Context(db);
            await context.Database.MigrateAsync();
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static async Task<(Guid OwnerId, Guid ProjectId)> SeedAsync(DisposableMySqlDatabase db)
    {
        await using var context = Context(db);
        var ownerId = Guid.NewGuid();
        var email = $"{ownerId:N}@example.invalid";
        context.Add(new UserRecord { Id = ownerId, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic-hash", IsActive = true, CreatedAtUtc = Now });
        await context.SaveChangesAsync();
        var project = new Project { OwnerId = ownerId, Name = "synthetic project", CreatedAtUtc = Now };
        await new ProjectRepository(context).AddAsync(project, default);
        return (ownerId, project.Id);
    }
}
