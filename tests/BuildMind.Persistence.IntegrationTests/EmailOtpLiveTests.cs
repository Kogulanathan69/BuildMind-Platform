using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class EmailOtpLiveTests
{
    private const string Code = "123456";
    private static readonly byte[] Key = Enumerable.Repeat((byte)165, 32).ToArray();
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Account_security_status_reports_a_sign_up_code_verification()
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        await using var context = BuildMindMigrationTests.CreateContext(db.ConnectionString);
        await context.Database.MigrateAsync();
        var userId = Guid.NewGuid();
        var other = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        foreach (var id in new[] { userId, other })
            context.Add(new UserRecord { Id = id, Email = $"{id:N}@example.invalid", NormalizedEmail = $"{id:N}@EXAMPLE.INVALID", PasswordHash = "synthetic-test-only", IsActive = true, TokenVersion = 1, CreatedAtUtc = now });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var transactions = new TransactionRunner(new DbContextTransactionSource(context));
        var repo = new EmailOtpRepository(context, transactions, TimeProvider.System);
        var security = new BuildMind.Infrastructure.CaptainIntegration.MySqlAccountSecurityStore(context, transactions);
        Assert.False((await security.GetStatusAsync(userId, Ct)).EmailVerified);

        Assert.Equal(challengeId, await repo.IssueAsync(userId, 1, challengeId, EmailOtpCodec.Protect(userId, challengeId, Code, Key), Ct));
        context.ChangeTracker.Clear();
        Assert.True(await repo.VerifyAsync(userId, 1, challengeId, Code, Key, Ct));
        context.ChangeTracker.Clear();

        var status = await security.GetStatusAsync(userId, Ct);
        Assert.True(status.EmailVerified);
        Assert.NotNull(status.EmailVerifiedAtUtc);
        Assert.False(status.VerificationPending);
        Assert.False((await security.GetStatusAsync(other, Ct)).EmailVerified);
    }

    [Theory]
    [InlineData("persistence")]
    [InlineData("correct")]
    [InlineData("incorrect")]
    [InlineData("replay")]
    [InlineData("stale-version")]
    [InlineData("cooldown")]
    [InlineData("revocation")]
    [InlineData("concurrent")]
    [InlineData("stale-tracked-state")]
    public async Task Otp_atomic_security(string scenario)
    {
        await using var db = await DisposableMySqlDatabase.CreateAsync();
        await using var context = BuildMindMigrationTests.CreateContext(db.ConnectionString);
        await context.Database.MigrateAsync();
        var userId = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        var email = $"{userId:N}@example.invalid";
        var now = DateTimeOffset.UtcNow;
        context.Add(new UserRecord { Id = userId, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic-test-only", IsActive = true, TokenVersion = 1, CreatedAtUtc = now });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var repo = new EmailOtpRepository(context, new TransactionRunner(new DbContextTransactionSource(context)), TimeProvider.System);
        var hash = EmailOtpCodec.Protect(userId, challengeId, Code, Key);
        Assert.Equal(challengeId, await repo.IssueAsync(userId, 1, challengeId, hash, Ct));
        context.ChangeTracker.Clear();
        var stored = await context.Set<EmailOtpRecord>().AsNoTracking().SingleAsync(x => x.UserId == userId);
        Assert.Equal(challengeId, stored.ChallengeId);
        Assert.Equal(Convert.ToHexString(hash), stored.ProtectedCode);
        Assert.NotEqual(Code, stored.ProtectedCode);
        switch (scenario)
        {
            case "persistence":
                Assert.Null(stored.ConsumedAtUtc);
                Assert.Equal(0, stored.FailedAttempts);
                Assert.Equal(1, stored.ResendCount);
                break;
            case "correct":
                Assert.True(await repo.VerifyAsync(userId, 1, challengeId, Code, Key, Ct));
                break;
            case "incorrect":
                Assert.False(await repo.VerifyAsync(userId, 1, challengeId, "654321", Key, Ct));
                Assert.Equal(1, (await context.Set<EmailOtpRecord>().AsNoTracking().SingleAsync()).FailedAttempts);
                break;
            case "replay":
                Assert.True(await repo.VerifyAsync(userId, 1, challengeId, Code, Key, Ct));
                context.ChangeTracker.Clear();
                Assert.False(await repo.VerifyAsync(userId, 2, challengeId, Code, Key, Ct));
                break;
            case "stale-version":
                await context.Set<UserRecord>().Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenVersion, 2L));
                Assert.False(await repo.VerifyAsync(userId, 1, challengeId, Code, Key, Ct));
                break;
            case "cooldown":
                var next = Guid.NewGuid();
                Assert.Null(await repo.IssueAsync(userId, 1, next, EmailOtpCodec.Protect(userId, next, Code, Key), Ct));
                Assert.Equal(challengeId, (await context.Set<EmailOtpRecord>().AsNoTracking().SingleAsync()).ChallengeId);
                break;
            case "revocation":
                var tokenId = Guid.NewGuid();
                context.Add(new RefreshTokenRecord { Id = tokenId, UserId = userId, FamilyId = Guid.NewGuid(), TokenHash = new string('A', 64), CreatedAtUtc = now, ExpiresAtUtc = now.AddDays(7), AbsoluteExpiresAtUtc = now.AddDays(30) });
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();
                Assert.True(await repo.VerifyAsync(userId, 1, challengeId, Code, Key, Ct));
                var revoked = await context.Set<RefreshTokenRecord>().AsNoTracking().SingleAsync(t => t.Id == tokenId);
                Assert.NotNull(revoked.RevokedAtUtc);
                Assert.Equal("email_verified", revoked.RevocationReason);
                break;
            case "stale-tracked-state":
                Assert.False(await repo.VerifyAsync(userId, 1, challengeId, "654321", Key, Ct)); await using (var otherContext = BuildMindMigrationTests.CreateContext(db.ConnectionString)) { var otherRepo = new EmailOtpRepository(otherContext, new TransactionRunner(new DbContextTransactionSource(otherContext)), TimeProvider.System); Assert.False(await otherRepo.VerifyAsync(userId, 1, challengeId, "654321", Key, Ct)); } Assert.False(await repo.VerifyAsync(userId, 1, challengeId, "654321", Key, Ct)); Assert.Equal(3, (await context.Set<EmailOtpRecord>().AsNoTracking().SingleAsync()).FailedAttempts); break;
            case "concurrent":
                await using (var second = BuildMindMigrationTests.CreateContext(db.ConnectionString))
                {
                    var other = new EmailOtpRepository(second, new TransactionRunner(new DbContextTransactionSource(second)), TimeProvider.System);
                    var results = await Task.WhenAll(repo.VerifyAsync(userId, 1, challengeId, Code, Key, Ct), other.VerifyAsync(userId, 1, challengeId, Code, Key, Ct));
                    Assert.Single(results, x => x);
                }
                break;
            default: throw new InvalidOperationException("Unknown test scenario.");
        }
        var account = await context.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == userId);
        var verified = scenario is "correct" or "replay" or "revocation" or "concurrent";
        Assert.Equal(verified, account.EmailVerifiedAtUtc.HasValue);
        Assert.Equal(verified || scenario == "stale-version" ? 2L : 1L, account.TokenVersion);
        Assert.Equal(verified, (await context.Set<EmailOtpRecord>().AsNoTracking().SingleAsync()).ConsumedAtUtc.HasValue);
    }
}
