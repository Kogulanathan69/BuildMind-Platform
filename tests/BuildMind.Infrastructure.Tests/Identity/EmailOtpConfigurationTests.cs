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

    private static EmailOtpSmtpOptions FileSmtp(
        string path, string password = "") => new()
    {
        Host = "smtp.example.invalid",
        Port = 587,
        Username = "synthetic",
        Password = password,
        PasswordFile = path,
        FromAddress = "buildmind@example.invalid"
    };

    [Fact]
    public void LegacyPasswordResolutionPreserved()
    {
        Assert.Equal("synthetic-test-only",
            ValidSmtp().ResolvePassword());
    }

    [Fact]
    public void ValidPasswordFileAccepted()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, "synthetic-secret\n");
            var options = FileSmtp(path);
            options.Validate();
            Assert.Equal("synthetic-secret",
                options.ResolvePassword());
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void MissingPasswordFileRejected()
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            Guid.NewGuid().ToString("N"));

        var ex = Assert.Throws<InvalidOperationException>(
            () => FileSmtp(path).Validate());

        Assert.DoesNotContain(path, ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void EmptyPasswordFileRejected(string content)
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, content);
            Assert.Throws<InvalidOperationException>(
                () => FileSmtp(path).Validate());
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void ConflictingCredentialSourcesRejected()
    {
        var options = FileSmtp(
            "synthetic-path", "synthetic-password");

        var ex = Assert.Throws<InvalidOperationException>(
            () => options.Validate());

        Assert.DoesNotContain("synthetic-password", ex.Message);
        Assert.DoesNotContain("synthetic-path", ex.Message);
    }

    [Fact]
    public void DirectoryInsteadOfPasswordFileRejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => FileSmtp(System.IO.Path.GetTempPath()).Validate());
    }


    private static EmailOtpSmtpOptions RestrictedSmtp(
        string allowedRecipient, string host = "smtp.gmail.com") => new()
    {
        Host = host,
        Port = 587,
        Username = "synthetic",
        Password = "synthetic-test-only",
        FromAddress = "owner@example.invalid",
        AllowedRecipient = allowedRecipient
    };

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid-address")]
    [InlineData("Owner <owner@example.invalid>")]
    [InlineData("owner@example.invalid,other@example.invalid")]
    public void GmailRecipientRestrictionRequired(string recipient)
    {
        var options = RestrictedSmtp(recipient);

        Assert.Throws<InvalidOperationException>(
            () => options.Validate());

        Assert.False(options.IsRecipientAllowed(
            "owner@example.invalid"));
    }

    [Theory]
    [InlineData("owner@example.invalid", true)]
    [InlineData("OWNER@EXAMPLE.INVALID", true)]
    [InlineData("other@example.invalid", false)]
    [InlineData("owner@example.invalid,other@example.invalid", false)]
    [InlineData("owner@example.invalid;other@example.invalid", false)]
    [InlineData("Owner <owner@example.invalid>", false)]
    [InlineData("invalid-address", false)]
    [InlineData("", false)]
    public void RestrictedRecipientPolicy(
        string recipient, bool expected)
    {
        var options = RestrictedSmtp("owner@example.invalid");

        options.Validate();

        Assert.Equal(expected,
            options.IsRecipientAllowed(recipient));
    }

    [Fact]
    public void MailpitWithoutRecipientRestrictionPreserved()
    {
        var options = RestrictedSmtp("", "mailpit");

        options.Validate();

        Assert.True(options.IsRecipientAllowed(
            "guest@example.invalid"));

        Assert.True(options.IsRecipientAllowed(
            "another@example.invalid"));
    }

    [Fact]
    public void GmailHostComparisonIsCaseInsensitive()
    {
        var options = RestrictedSmtp("", "SMTP.GMAIL.COM");

        Assert.Throws<InvalidOperationException>(
            () => options.Validate());

        Assert.False(options.IsRecipientAllowed(
            "owner@example.invalid"));
    }

    [Fact]
    public void ExplicitRestrictionAppliesToMailpit()
    {
        var options = RestrictedSmtp(
            "owner@example.invalid", "mailpit");

        options.Validate();

        Assert.True(options.IsRecipientAllowed(
            "owner@example.invalid"));

        Assert.False(options.IsRecipientAllowed(
            "other@example.invalid"));
    }


    [Theory]
    [InlineData("other@example.invalid")]
    [InlineData("owner@example.invalid,other@example.invalid")]
    [InlineData("owner@example.invalid;other@example.invalid")]
    [InlineData("Owner <owner@example.invalid>")]
    [InlineData("")]
    public async System.Threading.Tasks.Task
        SenderRejectsUnauthorizedRecipientBeforeCredentialRead(
            string recipient)
    {
        var options = new EmailOtpSmtpOptions
        {
            Host = "smtp.gmail.com",
            Port = 587,
            Username = "synthetic",
            PasswordFile = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                Guid.NewGuid().ToString("N")),
            FromAddress = "owner@example.invalid",
            AllowedRecipient = "owner@example.invalid"
        };

        var sender = new SmtpEmailOtpSender(options);

        var ex = await Assert.ThrowsAsync<System.Net.Mail.SmtpException>(
            () => sender.SendAsync(
                recipient,
                "123456",
                DateTimeOffset.UtcNow.AddMinutes(5),
                System.Threading.CancellationToken.None));

        Assert.Equal("SMTP recipient is not permitted.", ex.Message);
    }

    [Fact]
    public async System.Threading.Tasks.Task
        SenderRejectsGmailWithoutAllowlist()
    {
        var sender = new SmtpEmailOtpSender(
            RestrictedSmtp(""));

        await Assert.ThrowsAsync<System.Net.Mail.SmtpException>(
            () => sender.SendAsync(
                "owner@example.invalid",
                "123456",
                DateTimeOffset.UtcNow.AddMinutes(5),
                System.Threading.CancellationToken.None));
    }

    [Fact]
    public async System.Threading.Tasks.Task
        AuthorizedRecipientWithMissingCredentialFileRejected()
    {
        var options = new EmailOtpSmtpOptions
        {
            Host = "smtp.gmail.com",
            Port = 587,
            Username = "synthetic",
            PasswordFile = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                Guid.NewGuid().ToString("N")),
            FromAddress = "owner@example.invalid",
            AllowedRecipient = "owner@example.invalid"
        };

        var sender = new SmtpEmailOtpSender(options);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sender.SendAsync(
                "owner@example.invalid",
                "123456",
                DateTimeOffset.UtcNow.AddMinutes(5),
                System.Threading.CancellationToken.None));

        Assert.DoesNotContain(options.PasswordFile, ex.Message);
    }


    private static EmailOtpSmtpOptions CustomerSmtp(string mode = "Customer") => new()
    {
        Host = "smtp.gmail.com",
        Port = 587,
        Username = "synthetic",
        Password = "synthetic-test-only",
        FromAddress = "owner@example.invalid",
        RecipientMode = mode
    };

    [Theory]
    [InlineData("customer.one@example.invalid", true)]
    [InlineData("Other.Customer+tag@example.invalid", true)]
    [InlineData("owner@example.invalid", true)]
    [InlineData("Customer <customer@example.invalid>", false)]
    [InlineData("a@example.invalid,b@example.invalid", false)]
    [InlineData("a@example.invalid;b@example.invalid", false)]
    [InlineData("invalid-address", false)]
    [InlineData("", false)]
    public void CustomerModeAllowsOnlySingleWellFormedAddresses(
        string recipient, bool expected)
    {
        var options = CustomerSmtp();

        options.Validate();

        Assert.Equal(expected, options.IsRecipientAllowed(recipient));
    }

    [Fact]
    public void CustomerModeOnGmailNeedsNoAllowedRecipient()
    {
        CustomerSmtp("customer").Validate();
    }

    [Fact]
    public void RestrictedModeIsTheDefaultAndStillBlocksOtherCustomers()
    {
        var options = RestrictedSmtp("owner@example.invalid");

        options.Validate();

        Assert.Equal("Restricted", options.RecipientMode);
        Assert.False(options.IsRecipientAllowed("customer@example.invalid"));
    }

    [Fact]
    public void UnknownRecipientModeRejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => CustomerSmtp("everyone").Validate());
    }

    [Theory]
    [InlineData("customer@example.invalid", "c***@example.invalid")]
    [InlineData("x", "***")]
    [InlineData("", "(none)")]
    public void DeliveryLogMasksRecipient(string input, string expected)
    {
        Assert.Equal(expected, SmtpDeliveryLog.MaskRecipient(input));
    }

    [Fact]
    public async System.Threading.Tasks.Task PasswordResetSenderRefusesDisallowedRecipientWithoutThrowing()
    {
        var options = RestrictedSmtp("owner@example.invalid");
        var sender = new SmtpPasswordResetEmailSender(
            options,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        Assert.False(await sender.SendAsync(
            "customer@example.invalid", "token", DateTimeOffset.UtcNow,
            System.Threading.CancellationToken.None));
    }
}
