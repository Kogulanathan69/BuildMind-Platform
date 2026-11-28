using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Identity;

/// <summary>
/// Account session state (STEP 05 decisions 1 and 2). Reads are a primary-key lookup; every write runs in one
/// transaction and increments <c>users.token_version</c> with a single atomic SQL expression.
/// </summary>
internal sealed class UserSessionStore(BuildMindDbContext context, TransactionRunner transactions) : IUserSessionStore
{
    public Task<UserSecurityState?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Set<UserRecord>()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserSecurityState(u.IsActive, u.TokenVersion, u.EmailVerifiedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> RevokeAllSessionsAsync(
        Guid userId, DateTimeOffset nowUtc, string reason, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async token =>
        {
            var users = await context.Set<UserRecord>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenVersion, u => u.TokenVersion + 1), token);
            if (users == 0)
                return false;

            await SessionSql.RevokeUserRefreshTokensAsync(context, userId, nowUtc, reason, token);
            return true;
        }, cancellationToken);

    public Task<bool> DisableAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async token =>
        {
            var users = await context.Set<UserRecord>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.IsActive, false)
                    .SetProperty(u => u.TokenVersion, u => u.TokenVersion + 1), token);
            if (users == 0)
                return false;

            await SessionSql.RevokeUserRefreshTokensAsync(context, userId, nowUtc, "account_disabled", token);
            return true;
        }, cancellationToken);
}

/// <summary>Refresh-token rotation with replay detection (STEP 05 decision 3).</summary>
internal sealed class RefreshTokenStore(BuildMindDbContext context, TransactionRunner transactions) : IRefreshTokenStore
{
    public async Task CreateAsync(NewRefreshToken token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        await transactions.ExecuteAsync(async ct =>
        {
            var account = await SessionSql.LockAccountAsync(context, token.UserId, ct);
            if (account is null || !account.Value)
                throw new InvalidOperationException("Refresh token creation requires an active account.");
            if (token.ExpectedTokenVersion < 1 || !await context.Set<UserRecord>().AsNoTracking().AnyAsync(u => u.Id == token.UserId && u.IsActive && u.TokenVersion == token.ExpectedTokenVersion, ct))
                throw new SessionGenerationChangedException();
            context.Set<RefreshTokenRecord>().Add(new RefreshTokenRecord
            {
                Id = token.Id,
                UserId = token.UserId,
                FamilyId = token.FamilyId,
                TokenHash = token.TokenHash,
                CreatedAtUtc = token.CreatedAtUtc,
                ExpiresAtUtc = token.ExpiresAtUtc,
                AbsoluteExpiresAtUtc = token.AbsoluteExpiresAtUtc,
            });
            await context.SaveChangesAsync(ct);
        }, cancellationToken);
    }

    public Task<RefreshRotationResult> RotateAsync(
        string presentedTokenHash,
        Guid replacementId,
        string replacementTokenHash,
        DateTimeOffset nowUtc,
        TimeSpan slidingLifetime,
        CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async token =>
        {
            // Nonlocking identity lookup only: never lock a token before the owning account.
            var owner = await context.Set<RefreshTokenRecord>().AsNoTracking()
                .Where(t => t.TokenHash == presentedTokenHash)
                .Select(t => (Guid?)t.UserId).SingleOrDefaultAsync(token);
            if (owner is not Guid userId || await SessionSql.LockAccountAsync(context, userId, token) != true)
                return new RefreshRotationResult(RefreshRotationStatus.Invalid);

            // Re-read authoritative state after waiting for the account row (ReadCommitted).
            var current = await context.Set<RefreshTokenRecord>()
                .AsNoTracking()
                .Where(t => t.TokenHash == presentedTokenHash && t.UserId == userId)
                .Select(t => new { t.Id, t.UserId, t.FamilyId, t.ExpiresAtUtc, t.AbsoluteExpiresAtUtc, t.ConsumedAtUtc, t.RevokedAtUtc })
                .SingleOrDefaultAsync(token);

            if (current is null || current.RevokedAtUtc is not null)
                return new RefreshRotationResult(RefreshRotationStatus.Invalid);

            if (current.ConsumedAtUtc is not null)
                return await ReplayAsync(current.UserId, current.FamilyId, nowUtc, token);

            if (current.ExpiresAtUtc <= nowUtc || current.AbsoluteExpiresAtUtc <= nowUtc)
                return new RefreshRotationResult(RefreshRotationStatus.Expired);

            // Account lock serializes same-user writes. Keep CAS as a second integrity fence.
            var claimed = await context.Set<RefreshTokenRecord>()
                .Where(t => t.Id == current.Id && t.ConsumedAtUtc == null && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.ConsumedAtUtc, nowUtc)
                    .SetProperty(t => t.ReplacedByTokenId, replacementId), token);
            if (claimed != 1)
                throw new InvalidOperationException("Refresh state changed outside the account lock protocol.");

            var expiresAt = nowUtc.Add(slidingLifetime);
            if (expiresAt > current.AbsoluteExpiresAtUtc)
                expiresAt = current.AbsoluteExpiresAtUtc;

            context.Set<RefreshTokenRecord>().Add(new RefreshTokenRecord
            {
                Id = replacementId,
                UserId = current.UserId,
                FamilyId = current.FamilyId,
                TokenHash = replacementTokenHash,
                CreatedAtUtc = nowUtc,
                ExpiresAtUtc = expiresAt,
                AbsoluteExpiresAtUtc = current.AbsoluteExpiresAtUtc,
            });
            await context.SaveChangesAsync(token);

            var version = await context.Set<UserRecord>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenVersion).SingleAsync(token);
            return new RefreshRotationResult(RefreshRotationStatus.Rotated, current.UserId, expiresAt, version);
        }, cancellationToken);

    public Task<bool> RevokeFamilyAsync(
        string presentedTokenHash, Guid userId, DateTimeOffset nowUtc, string reason, CancellationToken cancellationToken) =>
        transactions.ExecuteAsync(async token =>
        {
            if (await SessionSql.LockAccountAsync(context, userId, token) is null)
                return false;
            var family = await context.Set<RefreshTokenRecord>()
                .AsNoTracking()
                .Where(t => t.TokenHash == presentedTokenHash && t.UserId == userId)
                .Select(t => (Guid?)t.FamilyId)
                .SingleOrDefaultAsync(token);
            if (family is not Guid familyId)
                return false;

            await SessionSql.RevokeFamilyAsync(context, userId, familyId, nowUtc, reason, token);
            return true;
        }, cancellationToken);

    private async Task<RefreshRotationResult> ReplayAsync(Guid userId, Guid familyId, DateTimeOffset nowUtc, CancellationToken token)
    {
        // A consumed token was presented again: assume theft. Revoke the family and every issued access token.
        // The caller already holds the user row. Update it before touching family rows.
        var updated = await context.Set<UserRecord>()
            .Where(u => u.Id == userId && u.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.TokenVersion, u => u.TokenVersion + 1), token);
        if (updated != 1)
            throw new InvalidOperationException("Replay account state changed outside lock protocol.");
        await SessionSql.RevokeFamilyAsync(context, userId, familyId, nowUtc, "replay_detected", token);
        return new RefreshRotationResult(RefreshRotationStatus.ReplayDetected, userId);
    }
}

/// <summary>Password-reset token persistence (STEP 05 decision 7). Endpoints stay unregistered until email exists.</summary>
internal sealed class PasswordResetRepository(BuildMindDbContext context, TransactionRunner transactions) : IPasswordResetRepository
{
    public Task<bool> ReplaceTokenAsync(PasswordResetTokenRecord token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        return transactions.ExecuteAsync(async ct =>
        {
            if (await SessionSql.LockAccountAsync(context, token.UserId, ct) is null)
                return false;
            await context.Set<PasswordResetRecord>().Where(r => r.UserId == token.UserId).ExecuteDeleteAsync(ct);
            context.Set<PasswordResetRecord>().Add(new PasswordResetRecord
            {
                UserId = token.UserId,
                TokenHash = token.TokenHash,
                CreatedAtUtc = token.CreatedAtUtc,
                ExpiresAtUtc = token.ExpiresAtUtc,
            });
            await context.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
    }

    public async Task<bool> ResetPasswordAtomicallyAsync(
        Guid userId, string tokenHash, string newPasswordHash, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        try
        {
            return await transactions.ExecuteAsync(async ct =>
            {
                if (await SessionSql.LockAccountAsync(context, userId, ct) != true)
                    return false;
                // Single-use: exactly one request can consume an unexpired, unconsumed token.
                var consumed = await context.Set<PasswordResetRecord>()
                    .Where(r => r.UserId == userId && r.TokenHash == tokenHash
                        && r.ConsumedAtUtc == null && r.ExpiresAtUtc > nowUtc)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.ConsumedAtUtc, nowUtc), ct);
                if (consumed == 0)
                    return false;

                var updated = await context.Set<UserRecord>()
                    .Where(u => u.Id == userId && u.IsActive)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.PasswordHash, newPasswordHash)
                        .SetProperty(u => u.TokenVersion, u => u.TokenVersion + 1), ct);
                if (updated == 0)
                    throw new ResetAbortedException(); // roll back the consumption: nothing changes

                await SessionSql.RevokeUserRefreshTokensAsync(context, userId, nowUtc, "password_reset", ct);
                return true;
            }, cancellationToken);
        }
        catch (ResetAbortedException)
        {
            return false;
        }
    }

    private sealed class ResetAbortedException : Exception;
}

internal static class SessionSql
{
    // All account-session mutations acquire the account primary-key lock before token rows.
    internal static async Task<bool?> LockAccountAsync(BuildMindDbContext context, Guid userId, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Account lock requires an active transaction.");
        var rows = await context.Database.SqlQuery<AccountLockRow>($"""
            SELECT CASE WHEN is_active THEN 1 ELSE 0 END AS ActiveFlag
            FROM users WHERE id = {userId} FOR UPDATE
            """).ToListAsync(token);
        var row = rows.SingleOrDefault();
        return row is null ? null : row.ActiveFlag == 1;
    }

    private sealed class AccountLockRow
    {
        public int ActiveFlag { get; set; }
    }

    public static Task<int> RevokeUserRefreshTokensAsync(
        BuildMindDbContext context, Guid userId, DateTimeOffset nowUtc, string reason, CancellationToken token) =>
        context.Set<RefreshTokenRecord>()
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, nowUtc)
                .SetProperty(t => t.RevocationReason, reason), token);

    public static Task<int> RevokeFamilyAsync(
        BuildMindDbContext context, Guid userId, Guid familyId, DateTimeOffset nowUtc, string reason, CancellationToken token) =>
        context.Set<RefreshTokenRecord>()
            .Where(t => t.UserId == userId && t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, nowUtc)
                .SetProperty(t => t.RevocationReason, reason), token);
}
