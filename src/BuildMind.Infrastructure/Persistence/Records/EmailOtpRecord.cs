using System;

namespace BuildMind.Infrastructure.Persistence.Records;

internal sealed class EmailOtpRecord
{
    public Guid UserId { get; set; }
    public Guid ChallengeId { get; set; }
    public string ProtectedCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }
    public int FailedAttempts { get; set; }
    public int WindowFailedAttempts { get; set; }
    public int ResendCount { get; set; }
    public DateTimeOffset WindowStartedAtUtc { get; set; }
    public DateTimeOffset NextSendAtUtc { get; set; }
}
