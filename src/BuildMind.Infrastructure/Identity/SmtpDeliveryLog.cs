using System.Net.Mail;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.Identity;

/// <summary>Sanitized SMTP delivery logging: never the code, token, password or full recipient address.</summary>
internal static class SmtpDeliveryLog
{
    public static string MaskRecipient(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "(none)";
        var at = email.LastIndexOf('@');
        return at < 1 ? "***" : email[0] + "***" + email[at..];
    }

    public static void Success(ILogger? log, string kind, string host, string recipient) =>
        log?.LogInformation("SMTP delivery accepted: kind={Kind} host={Host} recipient={Recipient}",
            kind, host, MaskRecipient(recipient));

    public static void Failure(ILogger? log, string kind, string host, string recipient, Exception ex)
    {
        if (log is null) return;
        var status = ex is SmtpException s ? s.StatusCode.ToString() : "n/a";
        log.LogWarning("SMTP delivery failed: kind={Kind} host={Host} recipient={Recipient} status={Status} error={Error}",
            kind, host, MaskRecipient(recipient), status, ex.GetType().Name);
    }

    public static void Rejected(ILogger? log, string kind, string host, string recipient) =>
        log?.LogWarning("SMTP delivery refused by recipient policy: kind={Kind} host={Host} recipient={Recipient}",
            kind, host, MaskRecipient(recipient));
}
