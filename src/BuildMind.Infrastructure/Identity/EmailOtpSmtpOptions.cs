using System.Net.Mail;

namespace BuildMind.Infrastructure.Identity;

public sealed class EmailOtpSmtpOptions
{
    public const string SectionName = "Authentication:EmailOtp:Smtp";
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 587;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string PasswordFile { get; init; } = string.Empty;
    public string FromAddress { get; init; } = string.Empty;

    public string AllowedRecipient { get; init; } = string.Empty;

    public bool IsRecipientAllowed(string recipient)
    {
        if (string.IsNullOrWhiteSpace(AllowedRecipient))
            return !string.Equals(Host, "smtp.gmail.com",
                StringComparison.OrdinalIgnoreCase);

        return MailAddress.TryCreate(recipient, out var address)
            && string.Equals(recipient, address.Address,
                StringComparison.OrdinalIgnoreCase)
            && string.Equals(address.Address, AllowedRecipient,
                StringComparison.OrdinalIgnoreCase);
    }

    public void Validate() => _ = ValidateAndResolvePassword();

    public string ValidateAndResolvePassword()
    {
        if (string.IsNullOrWhiteSpace(Host) || Port < 1 || Port > 65535 || string.IsNullOrWhiteSpace(Username) || !MailAddress.TryCreate(FromAddress, out _))
            throw new InvalidOperationException("Email OTP SMTP configuration is invalid.");

        if ((!string.IsNullOrWhiteSpace(AllowedRecipient) ||
             string.Equals(Host, "smtp.gmail.com", StringComparison.OrdinalIgnoreCase))
            && (!MailAddress.TryCreate(AllowedRecipient, out var allowed)
                || !string.Equals(AllowedRecipient, allowed.Address,
                    StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                "SMTP recipient restriction is invalid.");

        return ResolvePassword();
    }

    public string ResolvePassword()
    {
        var hasPassword = !string.IsNullOrWhiteSpace(Password);
        var hasFile = !string.IsNullOrWhiteSpace(PasswordFile);

        if (hasPassword == hasFile)
            throw new InvalidOperationException(
                "Exactly one SMTP credential source must be configured.");

        if (hasPassword)
            return Password;

        string password;
        try
        {
            password = System.IO.File.ReadAllText(PasswordFile).Trim();
        }
        catch (Exception ex) when (
            ex is System.IO.IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException)
        {
            throw new InvalidOperationException(
                "SMTP credential file could not be read.");
        }

        if (string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException(
                "SMTP credential file is empty.");

        return password;
    }
}
