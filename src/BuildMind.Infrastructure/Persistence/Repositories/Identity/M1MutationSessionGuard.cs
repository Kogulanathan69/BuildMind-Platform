using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Identity;

internal sealed class M1MutationSessionGuard(BuildMindDbContext context, EmailOtpOptions? otpOptions = null)
{
    public async Task<bool> LockAndCheckAsync(Guid trustedActorId, long expectedTokenVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (trustedActorId == Guid.Empty || expectedTokenVersion < 1) return false;
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Account lock requires an active transaction.");

        var rows = await context.Database.SqlQuery<AccountSecurityRow>($"""
            SELECT CASE WHEN is_active THEN 1 ELSE 0 END AS ActiveFlag, token_version AS TokenVersion, CASE WHEN email_verified_at_utc IS NOT NULL THEN 1 ELSE 0 END AS EmailVerifiedFlag
            FROM users WHERE id = {trustedActorId} FOR UPDATE
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
        var account = rows.SingleOrDefault();
        return account is not null
            && account.ActiveFlag == 1
            && account.TokenVersion == expectedTokenVersion
            && (otpOptions?.Enabled != true || account.EmailVerifiedFlag == 1);
    }

    private sealed class AccountSecurityRow
    {
        public int ActiveFlag { get; set; }
        public long TokenVersion { get; set; }
        public int EmailVerifiedFlag { get; set; }
    }
}
