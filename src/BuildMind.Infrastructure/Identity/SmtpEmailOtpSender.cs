using System.Net;
using System.Net.Mail;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.Services;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.Identity;

public sealed class SmtpEmailOtpSender(EmailOtpSmtpOptions options, ILogger<SmtpEmailOtpSender>? logger = null) : IEmailOtpSender
{
    public async Task SendAsync(string email, string code, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.IsRecipientAllowed(email))
        {
            SmtpDeliveryLog.Rejected(logger, "email-otp", options.Host, email);
            throw new SmtpException("SMTP recipient is not permitted.");
        }

        var password = options.ValidateAndResolvePassword();
        if (!EmailOtpCodec.IsWellFormed(code)) throw new ArgumentException("Invalid OTP format.");
        using var message = new MailMessage(new MailAddress(options.FromAddress, options.FromDisplayName), new MailAddress(email));
        message.Subject = "BuildMind email verification";
        message.Body = $"Your BuildMind verification code is: {code}\nExpires at {expiresAtUtc.UtcDateTime:u}.\nDo not share this code. If you did not request it, ignore this message.";
        message.IsBodyHtml = false;
        using var client = new SmtpClient(options.Host, options.Port)
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(options.Username, password),
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        try
        {
            await client.SendMailAsync(message, cancellationToken);
            SmtpDeliveryLog.Success(logger, "email-otp", options.Host, email);
        }
        catch (Exception ex) when (ex is SmtpException or System.IO.IOException)
        {
            SmtpDeliveryLog.Failure(logger, "email-otp", options.Host, email, ex);
            throw;
        }
    }
}
