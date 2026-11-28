using System;
using System.Linq;
using Xunit;
using BuildMind.Application.Features.Auth.Services;
using BuildMind.Infrastructure.Identity;

namespace BuildMind.Infrastructure.Tests.Identity;

public sealed class EmailOtpConfigurationTests
{
    private static EmailOtpSmtpOptions ValidSmtp() => new()
    {
        Host = "smtp.example.invalid", Port = 587, Username = "synthetic",
        Password = "synthetic-test-only", FromAddress = "buildmind@example.invalid"
    };

    [Fact] public void OtpDisabledByDefault() => Assert.False(new EmailOtpOptions().Enabled);

    [Fact] public void ValidKeyAccepted() => Assert.Equal(32, new EmailOtpKey(Convert.ToBase64String(new byte[32])).Export().Length);

    [Fact] public void ShortKeyRejected() => Assert.Throws<ArgumentException>(() => new EmailOtpKey(Convert.ToBase64String(new byte[16])));

    [Fact] public void InvalidBase64Rejected() => Assert.Throws<FormatException>(() => new EmailOtpKey("invalid!"));

    [Fact] public void EmptyKeyRejected() => Assert.Throws<ArgumentException>(() => new EmailOtpKey(""));

    [Fact] public void ExportReturnsDefensiveCopy()
    {
        var original = Enumerable.Repeat((byte)165, 32).ToArray();
        var key = new EmailOtpKey(Convert.ToBase64String(original));
        var exported = key.Export();
        Array.Clear(exported, 0, exported.Length);
        Assert.Equal(original, key.Export());
    }

    [Fact] public void ValidSmtpConfigurationAccepted() => ValidSmtp().Validate();

    [Fact] public void MissingSmtpConfigurationRejected() => Assert.Throws<InvalidOperationException>(() => new EmailOtpSmtpOptions().Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void InvalidPortRejected(int port)
    {
        var options = new EmailOtpSmtpOptions { Host = "smtp.example.invalid", Port = port, Username = "test", Password = "test", FromAddress = "test@example.invalid" };
        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }

    [Fact] public void InvalidSenderRejected()
    {
        var options = new EmailOtpSmtpOptions { Host = "smtp.example.invalid", Username = "test", Password = "test", FromAddress = "invalid-address" };
        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }

    [Fact] public void MissingPasswordRejected()
    {
        var options = new EmailOtpSmtpOptions { Host = "smtp.example.invalid", Username = "test", FromAddress = "test@example.invalid" };
        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }
}
