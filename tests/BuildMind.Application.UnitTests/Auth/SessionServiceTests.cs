using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.DTOs;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Domain.Entities;
using Xunit;

namespace BuildMind.Application.UnitTests.Auth;

/// <summary>STEP 05 decisions 2-3: refresh-token codec and session orchestration (persistence is faked).</summary>
public sealed class SessionServiceTests
{
    private const string Password = "SyntheticPassword123!";
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Codec_generates_256_bit_url_safe_unique_tokens_and_hashes_deterministically()
    {
        var tokens = Enumerable.Range(0, 200).Select(_ => RefreshTokenCodec.Generate()).ToArray();

        Assert.All(tokens, t => Assert.True(RefreshTokenCodec.IsWellFormed(t)));
        Assert.All(tokens, t => Assert.Equal(43, t.Length));
        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(RefreshTokenCodec.Hash(tokens[0]), RefreshTokenCodec.Hash(tokens[0]));
        Assert.Equal(64, RefreshTokenCodec.Hash(tokens[0]).Length);
        Assert.NotEqual(tokens[0], RefreshTokenCodec.Hash(tokens[0]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]   // '+' is not base64url
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]  // 44 characters
    public void Codec_rejects_malformed_tokens(string? token)
    {
        Assert.False(RefreshTokenCodec.IsWellFormed(token));
        if (token is not null)
            Assert.Throws<ArgumentException>(() => RefreshTokenCodec.Hash(token));
    }

    [Fact]
    public async Task Login_without_refresh_tokens_enabled_issues_access_token_only()
    {
        var fx = new Fixture(enabled: false);

        var response = await fx.Service.LoginAsync(new LoginRequest { Email = fx.User.Email, Password = Password }, default);

        Assert.NotNull(response);
        Assert.Null(response!.RefreshToken);
        Assert.Empty(fx.Refresh.Created);
        Assert.Null(await fx.Service.RefreshAsync(RefreshTokenCodec.Generate(), default));
        Assert.Equal(0, fx.Refresh.Rotations);
    }

    [Fact]
    public async Task Login_with_refresh_tokens_stores_only_the_hash_with_bounded_lifetimes()
    {
        var fx = new Fixture(enabled: true);

        var response = await fx.Service.LoginAsync(new LoginRequest { Email = fx.User.Email, Password = Password }, default);

        var stored = Assert.Single(fx.Refresh.Created);
        Assert.Equal(RefreshTokenCodec.Hash(response!.RefreshToken!), stored.TokenHash);
        Assert.Equal(fx.User.Id, stored.UserId);
        Assert.Equal(fx.User.TokenVersion, stored.ExpectedTokenVersion);
        Assert.Equal(Now.AddDays(7), stored.ExpiresAtUtc);
        Assert.Equal(Now.AddDays(30), stored.AbsoluteExpiresAtUtc);
        Assert.Equal(stored.ExpiresAtUtc, response.RefreshTokenExpiresAtUtc);
    }

    [Fact]
    public async Task Failed_login_creates_no_session()
    {
        var fx = new Fixture(enabled: true);

        Assert.Null(await fx.Service.LoginAsync(new LoginRequest { Email = fx.User.Email, Password = "wrong-password-123" }, default));
        Assert.Empty(fx.Refresh.Created);
    }

    [Theory]
    [InlineData(RefreshRotationStatus.Invalid)]
    [InlineData(RefreshRotationStatus.Expired)]
    [InlineData(RefreshRotationStatus.ReplayDetected)]
    public async Task Non_rotated_tokens_never_produce_credentials(RefreshRotationStatus status)
    {
        var fx = new Fixture(enabled: true) { };
        fx.Refresh.NextResult = new RefreshRotationResult(status, fx.User.Id);

        Assert.Null(await fx.Service.RefreshAsync(RefreshTokenCodec.Generate(), default));
        Assert.Equal(0, fx.Tokens.Issued);
    }

    [Fact]
    public async Task Rotation_for_an_inactive_account_fails_without_a_second_revocation()
    {
        var fx = new Fixture(enabled: true, active: false);
        fx.Refresh.NextResult = new RefreshRotationResult(RefreshRotationStatus.Rotated, fx.User.Id, Now.AddDays(7), 1);

        Assert.Null(await fx.Service.RefreshAsync(RefreshTokenCodec.Generate(), default));
        Assert.Empty(fx.Sessions.Revocations);
        Assert.Equal(0, fx.Tokens.Issued);
    }

    [Fact]
    public async Task Successful_rotation_returns_a_new_refresh_token_and_access_token()
    {
        var fx = new Fixture(enabled: true);
        fx.Refresh.NextResult = new RefreshRotationResult(RefreshRotationStatus.Rotated, fx.User.Id, Now.AddDays(7), 1);
        var presented = RefreshTokenCodec.Generate();

        var response = await fx.Service.RefreshAsync(presented, default);

        Assert.NotNull(response);
        Assert.NotEqual(presented, response!.RefreshToken);
        Assert.Equal(RefreshTokenCodec.Hash(presented), fx.Refresh.LastPresentedHash);
        Assert.Equal(RefreshTokenCodec.Hash(response.RefreshToken!), fx.Refresh.LastReplacementHash);
        Assert.Equal(1, fx.Tokens.Issued);
    }

    [Fact]
    public async Task Logout_all_revokes_through_the_atomic_store()
    {
        var fx = new Fixture(enabled: true);

        Assert.True(await fx.Service.LogoutAllAsync(fx.User.Id, default));
        Assert.False(await fx.Service.LogoutAllAsync(Guid.Empty, default));
        Assert.Equal([(fx.User.Id, SessionService.ReasonLogoutAll)], fx.Sessions.Revocations);
    }

    [Fact]
    public void Lifetime_options_are_validated()
    {
        Assert.Throws<InvalidOperationException>(() => new RefreshTokenOptions { SlidingLifetime = TimeSpan.Zero }.Validate());
        Assert.Throws<InvalidOperationException>(() => new RefreshTokenOptions { SlidingLifetime = TimeSpan.FromDays(10), AbsoluteLifetime = TimeSpan.FromDays(5) }.Validate());
        Assert.Throws<InvalidOperationException>(() => new RefreshTokenOptions { AbsoluteLifetime = TimeSpan.FromDays(365) }.Validate());
        new RefreshTokenOptions().Validate();
    }

    // Hooks place the competing operation at a deterministic service boundary (no sleeps).
    private static void Advance(Fixture fx, bool active, long version) =>
        fx.Users.Current = User.Restore(fx.User.Id, fx.User.Email, fx.User.NormalizedEmail,
            fx.User.PasswordHash, null, null, active, Now, version);

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public async Task Missing_or_invalid_rotation_version_fails_closed(long? version)
    {
        var fx = new Fixture(true);
        fx.Refresh.NextResult = new(RefreshRotationStatus.Rotated, fx.User.Id, Now.AddDays(7), version);
        Assert.Null(await fx.Service.RefreshAsync(RefreshTokenCodec.Generate(), default));
        Assert.Equal(0, fx.Tokens.Issued);
    }

    [Theory]
    [InlineData("logout-all")]
    [InlineData("disable")]
    [InlineData("replay")]
    public async Task Revocation_between_rotation_commit_and_user_read_rejects_refresh(string operation)
    {
        var fx = new Fixture(true);
        fx.Refresh.NextResult = new(RefreshRotationStatus.Rotated, fx.User.Id, Now.AddDays(7), 1);
        fx.Users.BeforeRead = () => Advance(fx, operation != "disable", 2);
        Assert.Null(await fx.Service.RefreshAsync(RefreshTokenCodec.Generate(), default));
        Assert.Equal(0, fx.Tokens.Issued);
        Assert.Empty(fx.Sessions.Revocations);
    }

    [Fact]
    public async Task Revocation_after_user_read_never_rebases_issued_token_version()
    {
        var fx = new Fixture(true);
        fx.Refresh.NextResult = new(RefreshRotationStatus.Rotated, fx.User.Id, Now.AddDays(7), 1);
        fx.Tokens.BeforeIssue = () => Advance(fx, true, 2);
        Assert.NotNull(await fx.Service.RefreshAsync(RefreshTokenCodec.Generate(), default));
        Assert.Equal(1L, fx.Tokens.LastVersion);
        Assert.Equal(2L, fx.Users.Current.TokenVersion);
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("logout-all")]
    [InlineData("password-reset")]
    public async Task Login_with_stale_verified_credentials_cannot_create_session(string operation)
    {
        var fx = new Fixture(true);
        fx.Refresh.BeforeCreate = () => Advance(fx, operation != "disable", 2);
        Assert.Null(await fx.Service.LoginAsync(new LoginRequest { Email = fx.User.Email, Password = Password }, default));
        Assert.Empty(fx.Refresh.Created);
    }

    [Fact]
    public async Task Login_does_not_hide_unrelated_store_failure()
    {
        var fx = new Fixture(true);
        fx.Refresh.BeforeCreate = () => throw new InvalidOperationException("synthetic dependency failure");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fx.Service.LoginAsync(
            new LoginRequest { Email = fx.User.Email, Password = Password }, default));
        Assert.Empty(fx.Refresh.Created);
    }

    private sealed class Fixture
    {
        public Fixture(bool enabled, bool active = true)
        {
            User = global::BuildMind.Domain.Entities.User.Restore(Guid.NewGuid(), "dana@example.invalid", "DANA@EXAMPLE.INVALID",
                "hash:" + Password, null, null, active, Now);
            Users = new Users(User);
            Refresh = new RefreshStore(Users);
            Service = new SessionService(
                new AuthenticationService(Users, new Passwords(), Tokens),
                Users, Tokens, Refresh, Sessions, new RefreshTokenOptions { Enabled = enabled }, new FixedTime());
        }

        public User User { get; }
        public Users Users { get; }
        public Tokens Tokens { get; } = new();
        public RefreshStore Refresh { get; }
        public SessionStore Sessions { get; } = new();
        public SessionService Service { get; }
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Users(User user) : IUserRepository
    {
        public User Current { get; set; } = user;
        public Action? BeforeRead { get; set; }
        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct)
        {
            BeforeRead?.Invoke();
            return Task.FromResult<User?>(id == Current.Id ? Current : null);
        }
        public Task<User?> GetByEmailAsync(string e, CancellationToken ct) => Task.FromResult<User?>(e == Current.NormalizedEmail ? Current : null);
        public Task<bool> ExistsByEmailAsync(string e, CancellationToken ct) => Task.FromResult(e == user.NormalizedEmail);
        public Task AddAsync(User u, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateAsync(User u, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Passwords : IPasswordHashService
    {
        public string HashPassword(string password) => "hash:" + password;
        public bool VerifyPassword(string password, string passwordHash) => passwordHash == "hash:" + password;
    }

    private sealed class Tokens : IAccessTokenIssuer
    {
        public int Issued { get; private set; }
        public long LastVersion { get; private set; }
        public Action? BeforeIssue { get; set; }
        public AccessTokenResult Issue(User user)
        {
            BeforeIssue?.Invoke();
            LastVersion = user.TokenVersion;
            Issued++;
            return new AccessTokenResult("access-" + Issued, Now.AddMinutes(15));
        }
    }

    private sealed class RefreshStore(Users users) : IRefreshTokenStore
    {
        public List<NewRefreshToken> Created { get; } = [];
        public RefreshRotationResult NextResult { get; set; } = new(RefreshRotationStatus.Invalid);
        public int Rotations { get; private set; }
        public string? LastPresentedHash { get; private set; }
        public string? LastReplacementHash { get; private set; }

        public Action? BeforeCreate { get; set; }
        public Task CreateAsync(NewRefreshToken token, CancellationToken ct)
        {
            BeforeCreate?.Invoke();
            if (!users.Current.IsActive || users.Current.TokenVersion != token.ExpectedTokenVersion || token.ExpectedTokenVersion < 1)
                throw new SessionCreationRejectedException();
            Created.Add(token);
            return Task.CompletedTask;
        }

        public Task<RefreshRotationResult> RotateAsync(string presented, Guid id, string replacement, DateTimeOffset now, TimeSpan sliding, CancellationToken ct)
        {
            Rotations++;
            LastPresentedHash = presented;
            LastReplacementHash = replacement;
            return Task.FromResult(NextResult);
        }

        public Task<bool> RevokeFamilyAsync(string presented, Guid userId, DateTimeOffset now, string reason, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class SessionStore : IUserSessionStore
    {
        public List<(Guid, string)> Revocations { get; } = [];
        public Task<UserSecurityState?> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult<UserSecurityState?>(null);
        public Task<bool> RevokeAllSessionsAsync(Guid userId, DateTimeOffset now, string reason, CancellationToken ct)
        {
            Revocations.Add((userId, reason));
            return Task.FromResult(true);
        }

        public Task<bool> DisableAsync(Guid userId, DateTimeOffset now, CancellationToken ct) => Task.FromResult(true);
    }
}
