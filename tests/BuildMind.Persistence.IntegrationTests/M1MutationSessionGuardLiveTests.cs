using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Connections;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M1MutationSessionGuardLiveTests
{
    [Fact]
    public async Task D07_account_and_session_version_are_checked_under_lock()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var options = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(options, db.ConnectionString, 30);
        await using (var setup = new BuildMindDbContext(options.Options))
        {
            await setup.Database.MigrateAsync();
            var id = Guid.NewGuid();
            var email = $"{id:N}@example.invalid";
            setup.Add(new UserRecord { Id = id, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic", IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow });
            await setup.SaveChangesAsync();
            await using var transaction = await setup.Database.BeginTransactionAsync();
            var guard = new M1MutationSessionGuard(setup);
            Assert.True(await guard.LockAndCheckAsync(id, 1, default));
            Assert.False(await guard.LockAndCheckAsync(id, 2, default));
            Assert.False(await guard.LockAndCheckAsync(Guid.NewGuid(), 1, default));
            await transaction.CommitAsync();
        }
    }

    [Fact]
    public async Task D07_disabled_account_and_revoked_version_are_denied()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        var options = new DbContextOptionsBuilder<BuildMindDbContext>();
        MySqlContextOptions.Apply(options, db.ConnectionString, 30);
        await using var context = new BuildMindDbContext(options.Options);
        await context.Database.MigrateAsync();
        var id = Guid.NewGuid();
        var email = $"{id:N}@example.invalid";
        context.Add(new UserRecord { Id = id, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic", IsActive = false, CreatedAtUtc = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();
        await using (var tx = await context.Database.BeginTransactionAsync())
        {
            var guard = new M1MutationSessionGuard(context);
            Assert.False(await guard.LockAndCheckAsync(id, 1, default));
            await tx.CommitAsync();
        }
        await context.Set<UserRecord>().Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, true).SetProperty(u => u.TokenVersion, 2L));
        await using (var tx = await context.Database.BeginTransactionAsync())
        {
            var guard = new M1MutationSessionGuard(context);
            Assert.False(await guard.LockAndCheckAsync(id, 1, default));
            Assert.True(await guard.LockAndCheckAsync(id, 2, default));
            await tx.CommitAsync();
        }
    }
}
