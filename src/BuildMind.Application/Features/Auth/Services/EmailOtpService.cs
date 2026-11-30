using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth;
using BuildMind.Application.Features.Auth.Abstractions;

namespace BuildMind.Application.Features.Auth.Services;

public sealed class EmailOtpKey
{
    private readonly byte[] _key;
    public EmailOtpKey(string base64Key)
    {
        _key = Convert.FromBase64String(base64Key);
        if (_key.Length < 32) throw new ArgumentException("OTP signing key must be at least 256 bits.");
    }
    public byte[] Export() => (byte[])_key.Clone();
}

public sealed class EmailOtpService(IUserRepository users, IEmailOtpRepository repository, IEmailOtpSender sender, EmailOtpKey secret, EmailOtpOptions options, TimeProvider clock, IPasswordHashService passwords)
{
    public const string GenericResponse = "If an eligible account exists, a verification code will be sent.";

    public async Task<Guid> SendAsync(string? email, string? password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Enabled) throw new InvalidOperationException("Email OTP is disabled.");
        var challengeId = Guid.NewGuid();
        if (!ValidEmail(email) || !ValidPassword(password)) return challengeId;
        var user = await users.GetByEmailAsync(email!.Trim().ToUpperInvariant(), cancellationToken);
        if (user is null) { _ = passwords.HashPassword(password!); return challengeId; }
        if (!passwords.VerifyPassword(password!, user.PasswordHash) || !user.IsActive || user.EmailVerifiedAtUtc is not null) return challengeId;
        var code = EmailOtpCodec.Generate();
        var key = DeriveVersionKey(user.TokenVersion);
        byte[] hash;
        try { hash = EmailOtpCodec.Protect(user.Id, challengeId, code, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
        Guid? issued;
        try { issued = await repository.IssueAsync(user.Id, user.TokenVersion, challengeId, hash, cancellationToken); }
        finally { CryptographicOperations.ZeroMemory(hash); }
        if (issued is not null)
            {
            try
            {
                await sender.SendAsync(user.Email, code, clock.GetUtcNow().AddMinutes(EmailOtpCodec.ExpirationMinutes), cancellationToken);
            }
            catch (System.Net.Mail.SmtpException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Preserve the generic response; the persisted cooldown remains enforced.
            }
        }
        return challengeId;
    }

    public async Task<bool> VerifyAsync(string? email, string? password, Guid challengeId, string? code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Enabled || !ValidEmail(email) || !ValidPassword(password) || challengeId == Guid.Empty) return false;
        var user = await users.GetByEmailAsync(email!.Trim().ToUpperInvariant(), cancellationToken);
        if (user is null) { _ = passwords.HashPassword(password!); return false; }
        if (!passwords.VerifyPassword(password!, user.PasswordHash) || !user.IsActive || user.EmailVerifiedAtUtc is not null) return false;
        var key = DeriveVersionKey(user.TokenVersion);
        try { return await repository.VerifyAsync(user.Id, user.TokenVersion, challengeId, code, key, cancellationToken); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private byte[] DeriveVersionKey(long version)
    {
        var key = secret.Export();
        try { return HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes("BuildMind:otp:credential-version:" + version.ToString(System.Globalization.CultureInfo.InvariantCulture))); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static bool ValidPassword(string? password) => PasswordPolicy.IsValidLength(password);

    private static bool ValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 254 && new EmailAddressAttribute().IsValid(email.Trim());
}
