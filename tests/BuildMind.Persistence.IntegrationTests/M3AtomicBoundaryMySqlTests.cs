using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M3AtomicBoundaryMySqlTests
{
    [Fact]
    public async Task Owner_allowed_but_outsider_and_stale_version_denied()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        await using (var migration = BuildMindMigrationTests.CreateContext(db.ConnectionString))
            await migration.Database.MigrateAsync();

        var (owner, project) = await SeedAsync(db);
        await using var context = BuildMindMigrationTests.CreateContext(db.ConnectionString);
        var boundary = new M3MutationTransactionBoundary(
            context, new TransactionRunner(new DbContextTransactionSource(context)));

        var calls = 0;
        var result = await boundary.ExecuteAsync(
            Scope(project, owner, 1),
            _ => { calls++; return Task.FromResult(42); },
            CancellationToken.None);

        Assert.Equal(42, result);
        Assert.Equal(1, calls);

        await Assert.ThrowsAsync<M3MutationAuthorizationDeniedException>(() =>
            boundary.ExecuteAsync(
                Scope(project, Guid.NewGuid(), 1),
                _ => { calls++; return Task.FromResult(42); },
                CancellationToken.None));

        await using (var update = BuildMindMigrationTests.CreateContext(db.ConnectionString))
        {
            Assert.Equal(2,
                await new ProjectAuthorizationVersionStore(update)
                    .TryIncrementAsync(project, 1, CancellationToken.None));
        }

        await Assert.ThrowsAsync<M3MutationAuthorizationDeniedException>(() =>
            boundary.ExecuteAsync(
                Scope(project, owner, 1),
                _ => { calls++; return Task.FromResult(42); },
                CancellationToken.None));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Operation_failure_rolls_back_database_update()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        await using (var migration = BuildMindMigrationTests.CreateContext(db.ConnectionString))
            await migration.Database.MigrateAsync();

        var (owner, project) = await SeedAsync(db);
        await using var context = BuildMindMigrationTests.CreateContext(db.ConnectionString);
        var boundary = new M3MutationTransactionBoundary(
            context, new TransactionRunner(new DbContextTransactionSource(context)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            boundary.ExecuteAsync<int>(
                Scope(project, owner, 1),
                async token =>
                {
                    var updated = await context.Set<ProjectRecord>()
                        .Where(p => p.Id == project)
                        .ExecuteUpdateAsync(s =>
                            s.SetProperty(p => p.Name, "temporary-change"), token);

                    Assert.Equal(1, updated);
                    throw new InvalidOperationException("Synthetic rollback");
                },
                CancellationToken.None));

        await using var check = BuildMindMigrationTests.CreateContext(db.ConnectionString);
        var persistedName = await check.Set<ProjectRecord>()
            .Where(p => p.Id == project)
            .Select(p => p.Name)
            .SingleAsync();

        Assert.Equal("m3-atomic-test", persistedName);
    }

    private static AtomicMutationScope Scope(Guid project, Guid actor, long version) =>
        AtomicMutationScope.Create(
            project, Guid.NewGuid(), Guid.NewGuid(),
            ProvisionalMutationOperation.CandidateCreate,
            actor, new AuthorizationVersion(version));

    private static async Task<(Guid Owner, Guid Project)> SeedAsync(
        DisposableMySqlDatabase db)
    {
        await using var context = BuildMindMigrationTests.CreateContext(db.ConnectionString);

        var owner = Guid.NewGuid();
        var email = $"{owner:N}@example.invalid";

        context.Add(new UserRecord
        {
            Id = owner,
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            PasswordHash = "synthetic-hash",
            IsActive = true,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await context.SaveChangesAsync();

        var project = new Project
        {
            OwnerId = owner,
            Name = "m3-atomic-test",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        await new ProjectRepository(context).AddAsync(
            project, CancellationToken.None);

        return (owner, project.Id);
    }
}
