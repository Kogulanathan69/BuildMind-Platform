using System.Net.Mail;

namespace BuildMind.Infrastructure.Identity;

public sealed class EmailOtpSmtpOptions
{
    public const string SectionName = "Authentication:EmailOtp:Smtp";
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 587;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string FromAddress { get; init; } = string.Empty;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Port < 1 || Port > 65535 || string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password) || !MailAddress.TryCreate(FromAddress, out _))
            throw new InvalidOperationException("Email OTP SMTP configuration is invalid.");
    }
}
