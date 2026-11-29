namespace BuildMind.Application.Features.Auth.DTOs;

public sealed class SendEmailOtpRequest
{
    public required string Email { get; init; }
    public required string Password { get; init; }
}

public sealed class VerifyEmailOtpRequest
{
    public required string Email { get; init; }
    public required string Password { get; init; }
    public required Guid ChallengeId { get; init; }
    public required string Code { get; init; }
}
