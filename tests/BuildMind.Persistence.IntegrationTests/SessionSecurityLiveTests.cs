using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

/// <summary>
/// STEP 05 decisions 1-3 and 7 on a disposable MySQL 8.4 database (synthetic data only): atomic token-version
/// increments, refresh-token rotation and replay (including concurrent use), and single-use password reset.
/// The schema comes only from the committed migrations.
/// </summary>
public sealed class SessionSecurityLiveTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 21, 9, 0, 0, TimeSpan.Zero).AddTicks(123_450);

    [Fact]
    public async Task S01_concurrent_revocations_never_lose_a_token_version_increment()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var context = Context(db);
            Assert.True(await Sessions(context).RevokeAllSessionsAsync(userId, Now, "test", default));
        }));

        await using var check = Context(db);
        Assert.Equal(new UserSecurityState(true, 9), await Sessions(check).GetAsync(userId, default));
        Assert.False(await Sessions(check).RevokeAllSessionsAsync(Guid.NewGuid(), Now, "test", default));
    }

    [Fact]
    public async Task S02_rotation_then_replay_revokes_the_family_and_the_access_tokens()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        var first = await SeedRefreshAsync(db, userId, "A");

        await using (var context = Context(db))
        {
            var rotated = await Refresh(context).RotateAsync(first.TokenHash, Guid.NewGuid(), Hash("B"), Now, TimeSpan.FromDays(7), default);
            Assert.Equal(RefreshRotationStatus.Rotated, rotated.Status);
            Assert.Equal(userId, rotated.UserId);
        }

        await using (var context = Context(db))
        {
            var replay = await Refresh(context).RotateAsync(first.TokenHash, Guid.NewGuid(), Hash("C"), Now, TimeSpan.FromDays(7), default);
            Assert.Equal(RefreshRotationStatus.ReplayDetected, replay.Status);
            var second = await Refresh(context).RotateAsync(Hash("B"), Guid.NewGuid(), Hash("D"), Now, TimeSpan.FromDays(7), default);
            Assert.Equal(RefreshRotationStatus.Invalid, second.Status);  // the replacement was revoked with its family
        }

        await using var check = Context(db);
        Assert.Equal(2L, (await Sessions(check).GetAsync(userId, default))!.TokenVersion);
        Assert.All(await check.Set<RefreshTokenRecord>().AsNoTracking().ToListAsync(),
            t => Assert.Equal("replay_detected", t.RevocationReason));
    }

    [Fact]
    public async Task S03_concurrent_use_of_one_refresh_token_has_exactly_one_winner()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        var token = await SeedRefreshAsync(db, userId, "A");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
        {
            await using var context = Context(db);
            return (await Refresh(context).RotateAsync(token.TokenHash, Guid.NewGuid(), Hash("R" + i), Now, TimeSpan.FromDays(7), default)).Status;
        }));

        Assert.Equal(1, outcomes.Count(s => s == RefreshRotationStatus.Rotated));
        Assert.All(outcomes.Where(s => s != RefreshRotationStatus.Rotated),
            s => Assert.True(s is RefreshRotationStatus.ReplayDetected or RefreshRotationStatus.Invalid));
        await using var check = Context(db);
        var rows = await check.Set<RefreshTokenRecord>().AsNoTracking().ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, t => t.RevokedAtUtc == null);
        Assert.Equal(new UserSecurityState(true, 2), await Sessions(check).GetAsync(userId, default));
    }

    [Fact]
    public async Task S04_expiry_and_absolute_lifetime_are_enforced()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        var expired = await SeedRefreshAsync(db, userId, "old", expiresAt: Now.AddSeconds(-1));
        var capped = await SeedRefreshAsync(db, userId, "cap", absoluteExpiresAt: Now.AddDays(2));

        await using var context = Context(db);
        Assert.Equal(RefreshRotationStatus.Expired,
            (await Refresh(context).RotateAsync(expired.TokenHash, Guid.NewGuid(), Hash("x"), Now, TimeSpan.FromDays(7), default)).Status);
        var rotated = await Refresh(context).RotateAsync(capped.TokenHash, Guid.NewGuid(), Hash("y"), Now, TimeSpan.FromDays(7), default);
        Assert.Equal(Now.AddDays(2), rotated.ExpiresAtUtc);   // never beyond the absolute session limit
    }

    [Fact]
    public async Task S05_password_reset_is_single_use_and_revokes_every_session()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        await SeedRefreshAsync(db, userId, "session");

        await using (var context = Context(db))
        {
            Assert.True(await Resets(context).ReplaceTokenAsync(new PasswordResetTokenRecord(userId, Hash("reset"), Now, Now.AddMinutes(15)), default));
        }

        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(async i =>
        {
            await using var context = Context(db);
            return await Resets(context).ResetPasswordAtomicallyAsync(userId, Hash("reset"), "new-hash-" + i, Now, default);
        }));

        Assert.Equal(1, attempts.Count(ok => ok));
        await using var check = Context(db);
        var user = await check.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == userId);
        Assert.StartsWith("new-hash-", user.PasswordHash, StringComparison.Ordinal);
        Assert.Equal(2L, user.TokenVersion);
        Assert.All(await check.Set<RefreshTokenRecord>().AsNoTracking().ToListAsync(), t => Assert.Equal("password_reset", t.RevocationReason));
    }

    [Fact]
    public async Task S06_expired_wrong_or_inactive_resets_change_nothing()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        var inactiveId = await SeedUserAsync(db, isActive: false);

        await using (var context = Context(db))
        {
            await Resets(context).ReplaceTokenAsync(new PasswordResetTokenRecord(userId, Hash("expired"), Now.AddHours(-1), Now.AddSeconds(-1)), default);
            await Resets(context).ReplaceTokenAsync(new PasswordResetTokenRecord(inactiveId, Hash("inactive"), Now, Now.AddMinutes(15)), default);
        }

        await using (var context = Context(db))
        {
            Assert.False(await Resets(context).ResetPasswordAtomicallyAsync(userId, Hash("expired"), "x", Now, default));
            Assert.False(await Resets(context).ResetPasswordAtomicallyAsync(userId, Hash("wrong"), "x", Now, default));
            Assert.False(await Resets(context).ResetPasswordAtomicallyAsync(inactiveId, Hash("inactive"), "x", Now, default));
        }

        await using var check = Context(db);
        Assert.All(await check.Set<UserRecord>().AsNoTracking().ToListAsync(), u =>
        {
            Assert.Equal("synthetic-hash", u.PasswordHash);
            Assert.Equal(1L, u.TokenVersion);
        });
        // The inactive user's token was not consumed: the transaction rolled back.
        Assert.Null((await check.Set<PasswordResetRecord>().AsNoTracking().SingleAsync(r => r.UserId == inactiveId)).ConsumedAtUtc);
    }

    [Fact]
    public async Task S07_disable_and_family_revocation_are_scoped()
    {
        await using var db = await SchemaAsync();
        var alice = await SeedUserAsync(db);
        var bob = await SeedUserAsync(db);
        var aliceToken = await SeedRefreshAsync(db, alice, "alice");
        await SeedRefreshAsync(db, bob, "bob");

        await using (var context = Context(db))
        {
            Assert.False(await Refresh(context).RevokeFamilyAsync(aliceToken.TokenHash, bob, Now, "logout", default)); // not Bob's
            Assert.True(await Sessions(context).DisableAsync(alice, Now, default));
        }

        await using var check = Context(db);
        Assert.Equal(new UserSecurityState(false, 2), await Sessions(check).GetAsync(alice, default));
        Assert.Equal(new UserSecurityState(true, 1), await Sessions(check).GetAsync(bob, default));
        Assert.Null((await check.Set<RefreshTokenRecord>().AsNoTracking().SingleAsync(t => t.UserId == bob)).RevokedAtUtc);
    }

    // Scratch-only M1/M4 candidate regressions. No test retries or skipped assertions.
    [Theory]
    [InlineData("logout-all")]
    [InlineData("disable")]
    [InlineData("family")]
    public async Task S08_rotation_racing_revocation_leaves_no_live_token(string action)
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        var original = await SeedRefreshAsync(db, userId, "race");
        await using var rotating = Context(db);
        await using var revoking = Context(db);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<RefreshRotationStatus> Rotate()
        {
            await gate.Task;
            return (await Refresh(rotating).RotateAsync(original.TokenHash, Guid.NewGuid(), Hash("replacement"), Now, TimeSpan.FromDays(7), default)).Status;
        }
        async Task<bool> Revoke()
        {
            await gate.Task;
            return action switch
            {
                "logout-all" => await Sessions(revoking).RevokeAllSessionsAsync(userId, Now, "logout_all", default),
                "disable" => await Sessions(revoking).DisableAsync(userId, Now, default),
                _ => await Refresh(revoking).RevokeFamilyAsync(original.TokenHash, userId, Now, "logout", default)
            };
        }
        var rotation = Rotate(); var revocation = Revoke(); gate.SetResult(true);
        await Task.WhenAll(rotation, revocation);
        Assert.True(await revocation);
        Assert.True((await rotation) is RefreshRotationStatus.Rotated or RefreshRotationStatus.Invalid);
        await using var check = Context(db);
        var rows = await check.Set<RefreshTokenRecord>().AsNoTracking().Where(t => t.UserId == userId).ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, t => Assert.NotNull(t.RevokedAtUtc));
        Assert.Equal(new UserSecurityState(action != "disable", action == "family" ? 1L : 2L), await Sessions(check).GetAsync(userId, default));
    }

    [Fact]
    public async Task S09_rotation_racing_password_reset_leaves_no_live_token()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db);
        var original = await SeedRefreshAsync(db, userId, "race");
        await using (var seed = Context(db))
            Assert.True(await Resets(seed).ReplaceTokenAsync(new PasswordResetTokenRecord(userId, Hash("reset"), Now, Now.AddMinutes(15)), default));
        await using var rotating = Context(db);
        await using var resetting = Context(db);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<RefreshRotationStatus> Rotate()
        {
            await gate.Task;
            return (await Refresh(rotating).RotateAsync(original.TokenHash, Guid.NewGuid(), Hash("replacement"), Now, TimeSpan.FromDays(7), default)).Status;
        }
        async Task<bool> Reset()
        {
            await gate.Task;
            return await Resets(resetting).ResetPasswordAtomicallyAsync(userId, Hash("reset"), "candidate-hash", Now, default);
        }
        var rotation = Rotate(); var reset = Reset(); gate.SetResult(true);
        await Task.WhenAll(rotation, reset);
        Assert.True(await reset);
        Assert.True((await rotation) is RefreshRotationStatus.Rotated or RefreshRotationStatus.Invalid);
        await using var check = Context(db);
        var rows = await check.Set<RefreshTokenRecord>().AsNoTracking().Where(t => t.UserId == userId).ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, t => Assert.NotNull(t.RevokedAtUtc));
        Assert.Equal(new UserSecurityState(true, 2), await Sessions(check).GetAsync(userId, default));
        Assert.Equal("candidate-hash", (await check.Set<UserRecord>().AsNoTracking().SingleAsync(u => u.Id == userId)).PasswordHash);
    }

    [Fact]
    public async Task S10_family_revocation_cannot_cross_account_even_with_shared_family_id()
    {
        await using var db = await SchemaAsync();
        var a = await SeedUserAsync(db); var b = await SeedUserAsync(db);
        var first = await SeedRefreshAsync(db, a, "first");
        await using (var seed = Context(db))
            await Refresh(seed).CreateAsync(new NewRefreshToken(Guid.NewGuid(), b, first.FamilyId, Hash("other"), Now, Now.AddDays(7), Now.AddDays(30), 1L), default);
        await using (var c = Context(db))
            Assert.True(await Refresh(c).RevokeFamilyAsync(first.TokenHash, a, Now, "logout", default));
        await using var check = Context(db);
        Assert.NotNull((await check.Set<RefreshTokenRecord>().AsNoTracking().SingleAsync(t => t.UserId == a)).RevokedAtUtc);
        Assert.Null((await check.Set<RefreshTokenRecord>().AsNoTracking().SingleAsync(t => t.UserId == b)).RevokedAtUtc);
    }

    [Fact]
    public async Task S11_disabled_account_cannot_create_refresh_token()
    {
        await using var db = await SchemaAsync();
        var userId = await SeedUserAsync(db, isActive: false);
        await using (var c = Context(db))
            await Assert.ThrowsAsync<InvalidOperationException>(() => Refresh(c).CreateAsync(new NewRefreshToken(Guid.NewGuid(), userId, Guid.NewGuid(), Hash("disabled"), Now, Now.AddDays(7), Now.AddDays(30), 1L), default));
        await using var check = Context(db);
        Assert.False(await check.Set<RefreshTokenRecord>().AsNoTracking().AnyAsync(t => t.UserId == userId));
    }

    [Theory] [InlineData(0L)] [InlineData(1L)] [InlineData(3L)] public async Task S12_Stale_generation_cannot_create_refresh_token(long generation) { await using var db = await SchemaAsync(); var userId = await SeedUserAsync(db); await using var c = Context(db); Assert.True(await Sessions(c).RevokeAllSessionsAsync(userId, Now, "logout_all", default)); var token = new NewRefreshToken(Guid.NewGuid(), userId, Guid.NewGuid(), Hash("stale"), Now, Now.AddDays(7), Now.AddDays(30), generation); await Assert.ThrowsAsync<SessionGenerationChangedException>(() => Refresh(c).CreateAsync(token, default)); Assert.False(await c.Set<RefreshTokenRecord>().AsNoTracking().AnyAsync(t => t.UserId == userId)); await Refresh(c).CreateAsync(token with { ExpectedTokenVersion = 2L }, default); Assert.Equal(1, await c.Set<RefreshTokenRecord>().CountAsync(t => t.UserId == userId)); }

    [Fact] public async Task S13_creation_racing_logout_all_leaves_no_live_token() { await using var db = await SchemaAsync(); var userId = await SeedUserAsync(db); await using var creating = Context(db); await using var revoking = Context(db); var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); async Task<bool> Create() { await gate.Task; try { await Refresh(creating).CreateAsync(new NewRefreshToken(Guid.NewGuid(), userId, Guid.NewGuid(), Hash("race-create"), Now, Now.AddDays(7), Now.AddDays(30), 1L), default); return true; } catch (SessionGenerationChangedException) { return false; } } async Task<bool> Revoke() { await gate.Task; return await Sessions(revoking).RevokeAllSessionsAsync(userId, Now, "logout_all", default); } var creation = Create(); var revocation = Revoke(); gate.SetResult(true); await Task.WhenAll(creation, revocation); Assert.True(await revocation); await using var check = Context(db); Assert.False(await check.Set<RefreshTokenRecord>().AsNoTracking().AnyAsync(t => t.UserId == userId && t.RevokedAtUtc == null)); Assert.Equal(2L, (await Sessions(check).GetAsync(userId, default))!.TokenVersion); }

    [Fact] public async Task S14_rotation_carries_authoritative_generation() { await using var db = await SchemaAsync(); var userId = await SeedUserAsync(db); await using var c = Context(db); Assert.True(await Sessions(c).RevokeAllSessionsAsync(userId, Now, "logout_all", default)); var first = new NewRefreshToken(Guid.NewGuid(), userId, Guid.NewGuid(), Hash("fresh"), Now, Now.AddDays(7), Now.AddDays(30), 2L); await Refresh(c).CreateAsync(first, default); var rotated = await Refresh(c).RotateAsync(first.TokenHash, Guid.NewGuid(), Hash("next"), Now, TimeSpan.FromDays(7), default); Assert.Equal(RefreshRotationStatus.Rotated, rotated.Status); Assert.Equal(2L, rotated.TokenVersion); Assert.True(await Sessions(c).RevokeAllSessionsAsync(userId, Now, "logout_all", default)); Assert.Equal(3L, (await Sessions(c).GetAsync(userId, default))!.TokenVersion); Assert.Equal(2L, rotated.TokenVersion); }

    private static string Hash(string seed) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)));

    private static UserSessionStore Sessions(BuildMindDbContext c) => new(c, Runner(c));
    private static RefreshTokenStore Refresh(BuildMindDbContext c) => new(c, Runner(c));
    private static PasswordResetRepository Resets(BuildMindDbContext c) => new(c, Runner(c));
    private static TransactionRunner Runner(BuildMindDbContext c) => new(new DbContextTransactionSource(c));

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
            Assert.Contains("20261120202215_AddSessionSecurity", context.Database.GetMigrations());
            await context.Database.MigrateAsync();
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static async Task<Guid> SeedUserAsync(DisposableMySqlDatabase db, bool isActive = true)
    {
        await using var context = Context(db);
        var id = Guid.NewGuid();
        var email = $"{id:N}@example.invalid";
        context.Add(new UserRecord
        {
            Id = id, Email = email, NormalizedEmail = email.ToUpperInvariant(), PasswordHash = "synthetic-hash",
            IsActive = isActive, CreatedAtUtc = Now,
        });
        await context.SaveChangesAsync();
        return id;
    }

    private static async Task<NewRefreshToken> SeedRefreshAsync(DisposableMySqlDatabase db, Guid userId, string seed,
        DateTimeOffset? expiresAt = null, DateTimeOffset? absoluteExpiresAt = null)
    {
        var token = new NewRefreshToken(Guid.NewGuid(), userId, Guid.NewGuid(), Hash(seed), Now.AddMinutes(-5),
            expiresAt ?? Now.AddDays(7), absoluteExpiresAt ?? Now.AddDays(30), 1L);
        await using var context = Context(db);
        await Refresh(context).CreateAsync(token, default);
        return token;
    }
}
