namespace BuildMind.Application.Features.Auth.Abstractions;

public interface IEmailOtpRepository
{
    Task<Guid?> IssueAsync(Guid userId, long expectedTokenVersion, Guid challengeId, byte[] protectedCode, CancellationToken cancellationToken);
    Task<bool> VerifyAsync(Guid userId, long expectedTokenVersion, Guid challengeId, string? code, byte[] key, CancellationToken cancellationToken);
}
