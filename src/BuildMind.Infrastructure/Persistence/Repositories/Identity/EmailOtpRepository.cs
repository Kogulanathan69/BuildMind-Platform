using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Identity;

internal sealed class EmailOtpRepository(BuildMindDbContext context, TransactionRunner transactions, TimeProvider clock) : IEmailOtpRepository
{
    private const int MaxWindowAttempts = 10;
    private const int MaxWindowSends = 5;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public Task<Guid?> IssueAsync(Guid userId, long expectedTokenVersion, Guid challengeId, byte[] protectedCode, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || challengeId == Guid.Empty || protectedCode is not { Length: 32 })
            throw new ArgumentException("Invalid OTP challenge.");
        var hash = Convert.ToHexString(protectedCode);
        return transactions.ExecuteAsync<Guid?>(async ct =>
        {
            var account = await SessionSql.LockAccountAsync(context, userId, ct);
            if (account is not { IsActive: true } || account.TokenVersion != expectedTokenVersion)
                return null;
            if (!await context.Set<UserRecord>().AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive && u.TokenVersion == expectedTokenVersion && u.EmailVerifiedAtUtc == null, ct))
                return null;
            var now = clock.GetUtcNow();
            foreach (var entry in context.ChangeTracker.Entries<EmailOtpRecord>().Where(e => e.Entity.UserId == userId).ToArray())
            {
                if (entry.State != EntityState.Unchanged) throw new InvalidOperationException("Unexpected pending OTP changes.");
                entry.State = EntityState.Detached;
            }
            var row = await context.Set<EmailOtpRecord>().SingleOrDefaultAsync(x => x.UserId == userId, ct);
            if (row is null)
            {
                row = new EmailOtpRecord { UserId = userId, WindowStartedAtUtc = now };
                context.Set<EmailOtpRecord>().Add(row);
            }
            else
            {
                if (row.ConsumedAtUtc is not null || now < row.NextSendAtUtc) return null;
                if (now >= row.WindowStartedAtUtc.Add(Window))
                {
                    row.WindowStartedAtUtc = now;
                    row.WindowFailedAttempts = 0;
                    row.ResendCount = 0;
                }
                if (row.WindowFailedAttempts >= MaxWindowAttempts || row.ResendCount >= MaxWindowSends) return null;
            }
            row.ChallengeId = challengeId;
            row.ProtectedCode = hash;
            row.CreatedAtUtc = now;
            row.ExpiresAtUtc = now.AddMinutes(EmailOtpCodec.ExpirationMinutes);
            row.NextSendAtUtc = now.AddSeconds(EmailOtpCodec.ResendCooldownSeconds);
            row.FailedAttempts = 0;
            row.ResendCount++;
            await context.SaveChangesAsync(ct);
            return challengeId;
        }, cancellationToken);
    }

    public Task<bool> VerifyAsync(Guid userId, long expectedTokenVersion, Guid challengeId, string? code, byte[] key, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async ct =>
        {
            var account = await SessionSql.LockAccountAsync(context, userId, ct);
            if (account is not { IsActive: true } || account.TokenVersion != expectedTokenVersion)
                return false;
            if (!await context.Set<UserRecord>().AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive && u.TokenVersion == expectedTokenVersion && u.EmailVerifiedAtUtc == null, ct))
                return false;
            var now = clock.GetUtcNow();
            foreach (var entry in context.ChangeTracker.Entries<EmailOtpRecord>().Where(e => e.Entity.UserId == userId).ToArray())
            {
                if (entry.State != EntityState.Unchanged) throw new InvalidOperationException("Unexpected pending OTP changes.");
                entry.State = EntityState.Detached;
            }
            var row = await context.Set<EmailOtpRecord>().SingleOrDefaultAsync(x => x.UserId == userId, ct);
            if (row is null || row.ChallengeId != challengeId || row.ConsumedAtUtc is not null || now >= row.ExpiresAtUtc) return false;
            if (row.FailedAttempts >= EmailOtpCodec.MaximumAttempts || row.WindowFailedAttempts >= MaxWindowAttempts) return false;
            var valid = EmailOtpCodec.Verify(userId, challengeId, code, key, Convert.FromHexString(row.ProtectedCode));
            if (!valid)
            {
                row.FailedAttempts++;
                row.WindowFailedAttempts++;
                await context.SaveChangesAsync(ct);
                return false;
            }
            row.ConsumedAtUtc = now;
            var updated = await context.Set<UserRecord>()
                .Where(u => u.Id == userId && u.IsActive && u.TokenVersion == expectedTokenVersion && u.EmailVerifiedAtUtc == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.EmailVerifiedAtUtc, (DateTimeOffset?)now)
                    .SetProperty(u => u.TokenVersion, u => u.TokenVersion + 1L), ct);
            if (updated != 1) throw new InvalidOperationException("Email verification state changed.");
            await SessionSql.RevokeUserRefreshTokensAsync(context, userId, now, "email_verified", ct);
            await context.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
}
