using System;
using Xunit;
using BuildMind.Application.Features.Auth.Services;

namespace BuildMind.Application.UnitTests.Auth;

public sealed class EmailOtpCodecTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid ChallengeId = Guid.NewGuid();
    private static readonly byte[] Key = new byte[32];

    [Fact]
    public void GeneratedCodesHaveValidFormat()
    {
        for (var i = 0; i < 1000; i++)
            Assert.True(EmailOtpCodec.IsWellFormed(EmailOtpCodec.Generate()));
    }

    [Theory]
    [InlineData("000000", true)]
    [InlineData("999999", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("abcdef", false)]
    [InlineData("123 45", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FormatValidation(string? code, bool valid) =>
        Assert.Equal(valid, EmailOtpCodec.IsWellFormed(code));

    [Fact]
    public void CorrectCodeVerifies()
    {
        var hash = EmailOtpCodec.Protect(UserId, ChallengeId, "123456", Key);
        Assert.True(EmailOtpCodec.Verify(UserId, ChallengeId, "123456", Key, hash));
    }

    [Fact]
    public void IncorrectCodeFails()
    {
        var hash = EmailOtpCodec.Protect(UserId, ChallengeId, "123456", Key);
        Assert.False(EmailOtpCodec.Verify(UserId, ChallengeId, "654321", Key, hash));
    }

    [Fact]
    public void DifferentUserFails()
    {
        var hash = EmailOtpCodec.Protect(UserId, ChallengeId, "123456", Key);
        Assert.False(EmailOtpCodec.Verify(Guid.NewGuid(), ChallengeId, "123456", Key, hash));
    }

    [Fact]
    public void DifferentChallengeFails()
    {
        var hash = EmailOtpCodec.Protect(UserId, ChallengeId, "123456", Key);
        Assert.False(EmailOtpCodec.Verify(UserId, Guid.NewGuid(), "123456", Key, hash));
    }

    [Fact]
    public void WeakKeyRejected() =>
        Assert.Throws<ArgumentException>(() => EmailOtpCodec.Protect(UserId, ChallengeId, "123456", new byte[16]));
}
