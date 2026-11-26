using BuildMind.Infrastructure.Persistence;

namespace BuildMind.Infrastructure.Persistence.Repositories.Identity;

internal sealed class M1MutationSessionGuard(BuildMindDbContext context)
{
    public async Task<bool> LockAndCheckAsync(Guid trustedActorId, long expectedTokenVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (trustedActorId == Guid.Empty || expectedTokenVersion < 1) return false;
        var state = await SessionSql.LockAccountAsync(context, trustedActorId, cancellationToken).ConfigureAwait(false);
        return state is { IsActive: true } && state.TokenVersion == expectedTokenVersion;
    }
}
