using BuildMind.Infrastructure.CaptainIntegration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

/// <summary>External email requires explicit enablement AND STARTTLS; loopback capture needs neither.</summary>
public sealed class SmtpDeliveryPolicyTests
{
    private static bool Configured(string host, string? allow = null, string? tls = null, string? from = "no-reply@buildmind.invalid")
    {
        var values = new Dictionary<string, string?>
        {
            ["CaptainIntegration:Email:SmtpHost"] = host, ["CaptainIntegration:Email:FromAddress"] = from,
            ["CaptainIntegration:Email:AllowExternalDelivery"] = allow, ["CaptainIntegration:Email:UseStartTls"] = tls,
        };
        return new SmtpEmailSender(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), NullLogger<SmtpEmailSender>.Instance).IsConfigured;
    }

    [Theory]
    [InlineData("127.0.0.1", null, null, true)]
    [InlineData("localhost", null, null, true)]
    [InlineData("smtp.example.com", null, null, false)]          // external not allowed
    [InlineData("smtp.example.com", "true", null, false)]        // allowed but plaintext -> refused
    [InlineData("smtp.example.com", "true", "false", false)]
    [InlineData("smtp.example.com", "true", "true", true)]       // allowed + STARTTLS
    public void Delivery_policy(string host, string? allow, string? tls, bool expected) => Assert.Equal(expected, Configured(host, allow, tls));

    [Fact]
    public void Missing_sender_is_not_configured() => Assert.False(Configured("127.0.0.1", from: null));

    private static SmtpEmailSender RestrictedSender(
        string? recipient,
        string host = "smtp.gmail.com",
        string? username = null,
        string? passwordFile = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["CaptainIntegration:Email:SmtpHost"] = host,
            ["CaptainIntegration:Email:SmtpPort"] = "587",
            ["CaptainIntegration:Email:FromAddress"] = "owner@example.invalid",
            ["CaptainIntegration:Email:AllowExternalDelivery"] = "true",
            ["CaptainIntegration:Email:UseStartTls"] = "true",
            ["CaptainIntegration:Email:AllowedRecipient"] = recipient,
            ["CaptainIntegration:Email:UserName"] = username,
            ["CaptainIntegration:Email:PasswordFile"] = passwordFile
        };

        return new SmtpEmailSender(
            new ConfigurationBuilder()
                .AddInMemoryCollection(values).Build(),
            NullLogger<SmtpEmailSender>.Instance);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid-address")]
    [InlineData("Owner <owner@example.invalid>")]
    [InlineData("owner@example.invalid,other@example.invalid")]
    public void GmailRequiresValidRecipientRestriction(string? recipient)
    {
        var sender = RestrictedSender(recipient);

        Assert.False(sender.IsConfigured);
        Assert.False(sender.IsRecipientAllowed(
            "owner@example.invalid"));
    }

    [Theory]
    [InlineData("owner@example.invalid", true)]
    [InlineData("OWNER@EXAMPLE.INVALID", true)]
    [InlineData("other@example.invalid", false)]
    [InlineData("Owner <owner@example.invalid>", false)]
    [InlineData("owner@example.invalid,other@example.invalid", false)]
    [InlineData("owner@example.invalid;other@example.invalid", false)]
    [InlineData("", false)]
    public void RestrictedRecipientPolicy(
        string recipient, bool expected)
    {
        var sender = RestrictedSender("owner@example.invalid");

        Assert.True(sender.IsConfigured);
        Assert.Equal(expected,
            sender.IsRecipientAllowed(recipient));
    }

    [Fact]
    public void MailpitDefaultRecipientPolicyPreserved()
    {
        var sender = RestrictedSender(null, "mailpit");

        Assert.True(sender.IsConfigured);
        Assert.True(sender.IsRecipientAllowed(
            "guest@example.invalid"));
    }

    [Fact]
    public void GmailHostComparisonIsCaseInsensitive()
    {
        var sender = RestrictedSender(null, "SMTP.GMAIL.COM");

        Assert.False(sender.IsConfigured);
    }

    [Fact]
    public async Task UnauthorizedSystemEmailRejected()
    {
        var sender = RestrictedSender("owner@example.invalid");

        Assert.False(await sender.SendAsync(
            "other@example.invalid",
            "Synthetic subject",
            "Synthetic body",
            CancellationToken.None));
    }

    [Fact]
    public async Task UnauthorizedPasswordRecoveryRejected()
    {
        var sender = RestrictedSender("owner@example.invalid");

        Assert.False(await sender.SendAsync(
            "other@example.invalid",
            "synthetic-reset-token",
            DateTimeOffset.UtcNow.AddMinutes(5),
            CancellationToken.None));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("synthetic", null)]
    [InlineData(null, "synthetic-path")]
    public async Task MissingOrPartialCredentialsRejected(
        string? username, string? passwordFile)
    {
        var sender = RestrictedSender(
            "owner@example.invalid",
            username: username,
            passwordFile: passwordFile);

        Assert.False(await sender.SendAsync(
            "owner@example.invalid",
            "Synthetic subject",
            "Synthetic body",
            CancellationToken.None));
    }

    [Fact]
    public async Task MissingCredentialFileRejected()
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            Guid.NewGuid().ToString("N"));

        var sender = RestrictedSender(
            "owner@example.invalid",
            username: "synthetic",
            passwordFile: path);

        Assert.False(await sender.SendAsync(
            "owner@example.invalid",
            "Synthetic subject",
            "Synthetic body",
            CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyCredentialFileRejected(string content)
    {
        var path = System.IO.Path.GetTempFileName();

        try
        {
            System.IO.File.WriteAllText(path, content);

            var sender = RestrictedSender(
                "owner@example.invalid",
                username: "synthetic",
                passwordFile: path);

            Assert.False(await sender.SendAsync(
                "owner@example.invalid",
                "Synthetic subject",
                "Synthetic body",
                CancellationToken.None));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

}
