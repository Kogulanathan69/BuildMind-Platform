using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BuildMind.Application.Features.Auth.Services;

public static class EmailOtpCodec
{
    public const int CodeLength = 6;
    public const int ExpirationMinutes = 5;
    public const int MaximumAttempts = 5;
    public const int ResendCooldownSeconds = 60;

    public static string Generate() =>
        RandomNumberGenerator.GetInt32(0, 1000000).ToString("D6", CultureInfo.InvariantCulture);

    public static bool IsWellFormed(string? code) =>
        code is { Length: CodeLength } && code.All(c => c >= '0' && c <= '9');

    public static byte[] Protect(Guid userId, Guid challengeId, string code, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < 32) throw new ArgumentException("OTP key must be at least 256 bits.", nameof(key));
        if (userId == Guid.Empty || challengeId == Guid.Empty) throw new ArgumentException("Invalid challenge identity.");
        if (!IsWellFormed(code)) throw new ArgumentException("Invalid OTP format.", nameof(code));
        var payload = Encoding.UTF8.GetBytes($"BuildMind:email-verification:v1:{userId:N}:{challengeId:N}:{code}");
        try { return HMACSHA256.HashData(key, payload); }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    public static bool Verify(Guid userId, Guid challengeId, string? code, byte[] key, byte[] expected)
    {
        if (!IsWellFormed(code) || expected is not { Length: 32 }) return false;
        var actual = Protect(userId, challengeId, code!, key);
        try { return CryptographicOperations.FixedTimeEquals(actual, expected); }
        finally { CryptographicOperations.ZeroMemory(actual); }
    }
}
