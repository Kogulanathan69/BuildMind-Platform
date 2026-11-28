using System.Linq;
using System;
using Xunit;
using BuildMind.Application.Features.Auth.Services;

namespace BuildMind.Application.UnitTests.Auth;

public sealed class EmailOtpChallengeTests
{
    private static readonly byte[] Key = new byte[32];
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);
    private static EmailOtpChallenge Create() => new(Guid.NewGuid(), Guid.NewGuid(), "123456", Key, Now);

    [Fact] public void CorrectCodeSucceeds() => Assert.Equal(EmailOtpVerificationResult.Verified, Create().Verify("123456", Key, Now));

    [Fact] public void IncorrectCodeFails() => Assert.Equal(EmailOtpVerificationResult.InvalidCode, Create().Verify("654321", Key, Now));

    [Fact] public void ExpiryBoundary() => Assert.Equal(EmailOtpVerificationResult.Expired, Create().Verify("123456", Key, Now.AddMinutes(5)));

    [Fact] public void BeforeExpirySucceeds() => Assert.Equal(EmailOtpVerificationResult.Verified, Create().Verify("123456", Key, Now.AddMinutes(5).AddTicks(-1)));

    [Fact] public void SingleUseEnforced()
    {
        var c = Create();
        Assert.Equal(EmailOtpVerificationResult.Verified, c.Verify("123456", Key, Now));
        Assert.Equal(EmailOtpVerificationResult.AlreadyConsumed, c.Verify("123456", Key, Now));
    }

    [Fact] public void AttemptLimitEnforced()
    {
        var c = Create();
        for (var i = 0; i < 4; i++) Assert.Equal(EmailOtpVerificationResult.InvalidCode, c.Verify("654321", Key, Now));
        Assert.Equal(EmailOtpVerificationResult.AttemptLimitReached, c.Verify("654321", Key, Now));
        Assert.Equal(5, c.FailedAttempts);
        Assert.Equal(EmailOtpVerificationResult.AttemptLimitReached, c.Verify("123456", Key, Now));
    }

    [Fact] public void ResendBeforeCooldownDenied() => Assert.False(Create().CanResend(Now.AddSeconds(59)));

    [Fact] public void ResendAtCooldownAllowed() => Assert.True(Create().CanResend(Now.AddSeconds(60)));

    [Fact] public void ConsumedChallengeCannotResend()
    {
        var c = Create();
        c.Verify("123456", Key, Now);
        Assert.False(c.CanResend(Now.AddSeconds(60)));
    }

    [Fact] public void MalformedCodeCountsAsFailure()
    {
        var c = Create();
        Assert.Equal(EmailOtpVerificationResult.InvalidCode, c.Verify(null, Key, Now));
        Assert.Equal(1, c.FailedAttempts);
    }

    [Fact] public void ProtectedCodeExportIsDefensiveCopy()
    {
        var c = Create();
        var hash = c.ExportProtectedCode();
        Array.Clear(hash, 0, hash.Length);
        Assert.Equal(EmailOtpVerificationResult.Verified, c.Verify("123456", Key, Now));
    }

    [Fact] public void ExpirationIsExactlyFiveMinutes() => Assert.Equal(Now.AddMinutes(5), Create().ExpiresAtUtc);

    [Fact] public void WrongKeyCannotVerify() => Assert.Equal(EmailOtpVerificationResult.InvalidCode, Create().Verify("123456", System.Linq.Enumerable.Repeat((byte)0xA5, 32).ToArray(), Now));

    [Fact] public void SuccessfulVerificationRecordsConsumption()
    {
        var c = Create();
        c.Verify("123456", Key, Now);
        Assert.Equal(Now, c.ConsumedAtUtc);
    }
}
