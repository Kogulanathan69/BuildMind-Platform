using System.Net;
using System.Net.Mail;
using BuildMind.Application.Features.Auth.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.Identity;

/// <summary>
/// Delivers password-reset instructions through the same SMTP account and recipient policy as the email OTP.
/// Returns false (never throws) on any delivery problem so the caller keeps its generic, non-enumerating response.
/// The token is only placed in the message body; it is never logged.
/// </summary>
public sealed class SmtpPasswordResetEmailSender(
    EmailOtpSmtpOptions options,
    IConfiguration configuration,
    ILogger<SmtpPasswordResetEmailSender>? logger = null) : IPasswordResetEmailSender
{
    public async Task<bool> SendAsync(string email, string token, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.IsRecipientAllowed(email))
        {
            SmtpDeliveryLog.Rejected(logger, "password-reset", options.Host, email);
            return false;
        }

        try
        {
            var password = options.ValidateAndResolvePassword();
            var baseUrl = configuration["CaptainIntegration:Email:PublicBaseUrl"];
            var link = string.IsNullOrWhiteSpace(baseUrl) ? "" :
                $"Reset link: {baseUrl.TrimEnd('/')}/reset-password?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}\n";
            using var message = new MailMessage(new MailAddress(options.FromAddress, options.FromDisplayName), new MailAddress(email));
            message.Subject = "BuildMind password reset";
            message.Body = $"A password reset was requested for your BuildMind account.\n{link}Reset code: {token}\nExpires at {expiresAtUtc.UtcDateTime:u}.\nIf you did not request this, ignore this message; your password has not changed.";
            message.IsBodyHtml = false;
            using var client = new SmtpClient(options.Host, options.Port)
            {
                EnableSsl = true,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(options.Username, password),
                DeliveryMethod = SmtpDeliveryMethod.Network
            };
            await client.SendMailAsync(message, cancellationToken);
            SmtpDeliveryLog.Success(logger, "password-reset", options.Host, email);
            return true;
        }
        catch (Exception ex) when (ex is SmtpException or System.IO.IOException or InvalidOperationException or FormatException)
        {
            SmtpDeliveryLog.Failure(logger, "password-reset", options.Host, email, ex);
            return false;
        }
    }
}
