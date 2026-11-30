using System;

namespace BuildMind.Application.Features.Auth.Services;

public enum EmailOtpVerificationResult
{
    Verified, InvalidCode, Expired, AttemptLimitReached, AlreadyConsumed
}

public sealed class EmailOtpChallenge
{
    public Guid UserId { get; }
    public Guid ChallengeId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public int FailedAttempts { get; private set; }
    public DateTimeOffset? ConsumedAtUtc { get; private set; }
    private readonly byte[] _protectedCode;

    public EmailOtpChallenge(Guid userId, Guid challengeId, string code, byte[] key, DateTimeOffset nowUtc)
    {
        UserId = userId;
        ChallengeId = challengeId;
        CreatedAtUtc = nowUtc.ToUniversalTime();
        ExpiresAtUtc = CreatedAtUtc.AddMinutes(EmailOtpCodec.ExpirationMinutes);
        _protectedCode = EmailOtpCodec.Protect(userId, challengeId, code, key);
    }

    public bool CanResend(DateTimeOffset nowUtc) =>
        ConsumedAtUtc is null && nowUtc >= CreatedAtUtc.AddSeconds(EmailOtpCodec.ResendCooldownSeconds);

    public byte[] ExportProtectedCode() => (byte[])_protectedCode.Clone();

    public EmailOtpVerificationResult Verify(string? code, byte[] key, DateTimeOffset nowUtc)
    {
        nowUtc = nowUtc.ToUniversalTime();
        if (ConsumedAtUtc is not null) return EmailOtpVerificationResult.AlreadyConsumed;
        if (nowUtc >= ExpiresAtUtc) return EmailOtpVerificationResult.Expired;
        if (FailedAttempts >= EmailOtpCodec.MaximumAttempts) return EmailOtpVerificationResult.AttemptLimitReached;
        if (!EmailOtpCodec.Verify(UserId, ChallengeId, code, key, _protectedCode))
        {
            FailedAttempts++;
            return FailedAttempts >= EmailOtpCodec.MaximumAttempts
                ? EmailOtpVerificationResult.AttemptLimitReached
                : EmailOtpVerificationResult.InvalidCode;
        }
        ConsumedAtUtc = nowUtc;
        return EmailOtpVerificationResult.Verified;
    }
}
