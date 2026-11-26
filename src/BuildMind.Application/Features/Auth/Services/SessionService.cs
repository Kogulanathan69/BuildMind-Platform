using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.DTOs;

namespace BuildMind.Application.Features.Auth.Services;

/// <summary>Session lifetimes. Access tokens stay at 15 minutes (decision 3); refresh tokens rotate on every use.</summary>
public sealed class RefreshTokenOptions
{
    public const string SectionName = "Authentication:RefreshTokens";

    /// <summary>Refresh tokens are issued and accepted only when explicitly enabled (default off).</summary>
    public bool Enabled { get; init; }

    /// <summary>Lifetime of each individual refresh token (renewed by rotation).</summary>
    public TimeSpan SlidingLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>Maximum lifetime of a login session regardless of rotation.</summary>
    public TimeSpan AbsoluteLifetime { get; init; } = TimeSpan.FromDays(30);

    public void Validate()
    {
        if (SlidingLifetime <= TimeSpan.Zero || AbsoluteLifetime < SlidingLifetime || AbsoluteLifetime > TimeSpan.FromDays(90))
            throw new InvalidOperationException("Refresh token lifetimes are invalid.");
    }
}

/// <summary>
/// Login, refresh-token rotation and logout (STEP 05 decisions 2 and 3). Failures are uniform (null/false) so
/// callers cannot distinguish unknown, expired, revoked and replayed tokens.
/// </summary>
public sealed class SessionService(
    AuthenticationService authentication,
    IUserRepository users,
    IAccessTokenIssuer accessTokens,
    IRefreshTokenStore refreshTokens,
    IUserSessionStore sessions,
    RefreshTokenOptions options,
    TimeProvider timeProvider)
{
    public const string ReasonLogout = "logout";
    public const string ReasonLogoutAll = "logout_all";
    public const string ReasonInactive = "account_inactive";

    public async Task<AuthResponse?> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var authenticated = await authentication.LoginWithEvidenceAsync(request, cancellationToken);
        if (authenticated is not { } evidence)
            return null;
        var response = evidence.Response;
        if (!options.Enabled)
            return response;

        var now = timeProvider.GetUtcNow();
        var token = RefreshTokenCodec.Generate();
        var expiresAt = now.Add(options.SlidingLifetime);
        try
        {
            await refreshTokens.CreateAsync(
                new NewRefreshToken(Guid.NewGuid(), response.User.Id, Guid.NewGuid(), RefreshTokenCodec.Hash(token),
                    now, expiresAt, now.Add(options.AbsoluteLifetime), evidence.TokenVersion),
                cancellationToken);
        }
        catch (SessionCreationRejectedException)
        {
            return null;
        }

        return WithRefresh(response, token, expiresAt);
    }

    public async Task<AuthResponse?> RefreshAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (!options.Enabled || !RefreshTokenCodec.IsWellFormed(refreshToken))
            return null;

        var now = timeProvider.GetUtcNow();
        var replacement = RefreshTokenCodec.Generate();
        var rotation = await refreshTokens.RotateAsync(
            RefreshTokenCodec.Hash(refreshToken!), Guid.NewGuid(), RefreshTokenCodec.Hash(replacement),
            now, options.SlidingLifetime, cancellationToken);

        if (rotation.Status != RefreshRotationStatus.Rotated || rotation.UserId is not Guid userId ||
            userId == Guid.Empty || rotation.TokenVersion is not long version || version < 1 ||
            rotation.ExpiresAtUtc is not DateTimeOffset expiry || expiry <= now)
            return null;

        var user = await users.GetByIdAsync(userId, cancellationToken);
        // Never rebase a committed rotation onto a newer security generation. If revocation happens
        // after this read, the JWT still carries the old generation and per-request validation rejects it.
        if (user is null || user.Id != userId || !user.IsActive || user.TokenVersion != version)
            return null;

        var access = accessTokens.Issue(user);
        return WithRefresh(new AuthResponse
        {
            AccessToken = access.AccessToken,
            TokenType = "Bearer",
            ExpiresAtUtc = access.ExpiresAtUtc,
            User = new UserResponse { Id = user.Id, Email = user.Email, IsActive = user.IsActive, CreatedAtUtc = user.CreatedAtUtc }
        }, replacement, expiry);
    }

    /// <summary>Ends one login session (its refresh-token family). Already issued access tokens expire naturally.</summary>
    public async Task<bool> LogoutAsync(Guid userId, string? refreshToken, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || !RefreshTokenCodec.IsWellFormed(refreshToken))
            return false;

        return await refreshTokens.RevokeFamilyAsync(
            RefreshTokenCodec.Hash(refreshToken!), userId, timeProvider.GetUtcNow(), ReasonLogout, cancellationToken);
    }

    /// <summary>Ends every session immediately: all access tokens (token version) and all refresh tokens.</summary>
    public Task<bool> LogoutAllAsync(Guid userId, CancellationToken cancellationToken) =>
        userId == Guid.Empty
            ? Task.FromResult(false)
            : sessions.RevokeAllSessionsAsync(userId, timeProvider.GetUtcNow(), ReasonLogoutAll, cancellationToken);

    private static AuthResponse WithRefresh(AuthResponse response, string token, DateTimeOffset expiresAt) => new()
    {
        AccessToken = response.AccessToken,
        TokenType = response.TokenType,
        ExpiresAtUtc = response.ExpiresAtUtc,
        User = response.User,
        RefreshToken = token,
        RefreshTokenExpiresAtUtc = expiresAt,
    };
}
