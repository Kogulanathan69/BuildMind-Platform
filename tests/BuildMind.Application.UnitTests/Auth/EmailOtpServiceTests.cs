using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.UnitTests.Auth;

public sealed class EmailOtpServiceTests
{
    private const string Email = "otp@example.invalid";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private sealed class Users : IUserRepository
    {
        public User? Current = new User { Email = Email, NormalizedEmail = Email.ToUpperInvariant(), PasswordHash = "SynthPass!2026" };
        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(Current?.Id == id ? Current : null);
        public Task<User?> GetByEmailAsync(string email, CancellationToken ct) => Task.FromResult(Current?.NormalizedEmail == email ? Current : null);
        public Task<bool> ExistsByEmailAsync(string email, CancellationToken ct) => Task.FromResult(Current?.NormalizedEmail == email);
        public Task AddAsync(User user, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateAsync(User user, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Repo : IEmailOtpRepository
    {
        public int Issues;
        public int Verifications;
        public bool AllowIssue = true;
        public Guid ChallengeId;
        public byte[]? Hash;
        public Task<Guid?> IssueAsync(Guid userId, long expectedTokenVersion, Guid challengeId, byte[] hash, CancellationToken ct)
        {
            Issues++; ChallengeId = challengeId; Hash = (byte[])hash.Clone();
            return Task.FromResult<Guid?>(AllowIssue ? challengeId : null);
        }
        public Task<bool> VerifyAsync(Guid userId, long expectedTokenVersion, Guid challengeId, string? code, byte[] key, CancellationToken ct)
        {
            Verifications++;
            return Task.FromResult(Hash is not null && ChallengeId == challengeId && EmailOtpCodec.Verify(userId, challengeId, code, key, Hash));
        }
    }

    private sealed class Sender : IEmailOtpSender
    {
        public int Sends;
        public string? Code;
        public bool Fail;
        public Task SendAsync(string email, string code, DateTimeOffset expiry, CancellationToken ct)
        {
            Sends++;
            if (Fail) throw new System.Net.Mail.SmtpException("Synthetic failure");
            Code = code; return Task.CompletedTask;
        }
    }

    private sealed class Passwords : IPasswordHashService
    {
        public string HashPassword(string password) => password;
        public bool VerifyPassword(string password, string passwordHash) => password == passwordHash;
    }
    private const string Password = "SynthPass!2026";
    private readonly Users users = new();
    private readonly Repo repo = new();
    private readonly Sender sender = new();
    private EmailOtpService Service(bool enabled = true) => new(users, repo, sender, new EmailOtpKey(Convert.ToBase64String(new byte[32])), new EmailOtpOptions { Enabled = enabled }, TimeProvider.System, new Passwords());

    [Fact] public async Task WrongPasswordCannotIssueOtp()
    {
        await Service().SendAsync(Email, "WrongPass!2026", Ct);
        Assert.Equal(0, repo.Issues); Assert.Equal(0, sender.Sends);
    }

    [Fact] public async Task WrongPasswordCannotVerifyOtp()
    {
        var service = Service(); var id = await service.SendAsync(Email, Password, Ct);
        Assert.False(await service.VerifyAsync(Email, "WrongPass!2026", id, sender.Code, Ct));
        Assert.Equal(0, repo.Verifications);
    }

    [Fact] public async Task EligibleAccountReceivesCode()
    {
        var id = await Service().SendAsync(Email, Password, Ct);
        Assert.NotEqual(Guid.Empty, id); Assert.Equal(1, repo.Issues); Assert.Equal(1, sender.Sends); Assert.True(EmailOtpCodec.IsWellFormed(sender.Code));
    }

    [Fact] public async Task UnknownAccountDoesNotSend()
    {
        users.Current = null; Assert.NotEqual(Guid.Empty, await Service().SendAsync(Email, Password, Ct)); Assert.Equal(0, sender.Sends); Assert.Equal(0, repo.Issues);
    }

    [Fact] public async Task InvalidEmailDoesNotSend()
    {
        await Service().SendAsync("invalid", Password, Ct); Assert.Equal(0, sender.Sends); Assert.Equal(0, repo.Issues);
    }

    [Fact] public async Task RepositoryDenialPreventsDelivery()
    {
        repo.AllowIssue = false; await Service().SendAsync(Email, Password, Ct); Assert.Equal(0, sender.Sends);
    }

    [Fact] public async Task SmtpFailureKeepsGenericResult()
    {
        sender.Fail = true; Assert.NotEqual(Guid.Empty, await Service().SendAsync(Email, Password, Ct)); Assert.Equal(1, sender.Sends);
    }

    [Fact] public async Task ValidCodeCanVerify()
    {
        var service = Service(); var id = await service.SendAsync(Email, Password, Ct); Assert.True(await service.VerifyAsync(Email, Password, id, sender.Code, Ct));
    }

    [Fact] public async Task WrongChallengeCannotVerify()
    {
        var service = Service(); await service.SendAsync(Email, Password, Ct); Assert.False(await service.VerifyAsync(Email, Password, Guid.NewGuid(), sender.Code, Ct));
    }

    [Fact] public async Task EmptyChallengeRejected()
    {
        Assert.False(await Service().VerifyAsync(Email, Password, Guid.Empty, "123456", Ct)); Assert.Equal(0, repo.Verifications);
    }

    [Fact] public async Task DisabledVerificationRejected()
    {
        Assert.False(await Service(false).VerifyAsync(Email, Password, Guid.NewGuid(), "123456", Ct)); Assert.Equal(0, repo.Verifications);
    }

    [Fact] public async Task DisabledSendingRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(false).SendAsync(Email, Password, Ct)); Assert.Equal(0, sender.Sends);
    }

    [Fact] public async Task UnknownUserCannotVerify()
    {
        users.Current = null; Assert.False(await Service().VerifyAsync(Email, Password, Guid.NewGuid(), "123456", Ct)); Assert.Equal(0, repo.Verifications);
    }

    [Fact] public async Task EightCharacterPasswordCanIssueAndVerifyOtpWhileSevenCannot()
    {
        const string eightChar = "Pass1234";
        users.Current = new User { Email = Email, NormalizedEmail = Email.ToUpperInvariant(), PasswordHash = eightChar };
        var service = Service();
        var rejectedId = await service.SendAsync(Email, "Pass123", Ct);
        var rejectedLongId = await service.SendAsync(Email, new string('a', 16), Ct);
        Assert.NotEqual(Guid.Empty, rejectedId);
        Assert.NotEqual(Guid.Empty, rejectedLongId);
        Assert.Equal(0, repo.Issues);
        Assert.Equal(0, sender.Sends);

        var id = await service.SendAsync(Email, eightChar, Ct);
        Assert.Equal(1, repo.Issues);
        Assert.Equal(1, sender.Sends);
        Assert.True(await service.VerifyAsync(Email, eightChar, id, sender.Code, Ct));
    }
}
