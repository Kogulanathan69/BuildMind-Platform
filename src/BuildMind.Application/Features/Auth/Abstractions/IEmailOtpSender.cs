namespace BuildMind.Application.Features.Auth.Abstractions;

public interface IEmailOtpSender
{
    Task SendAsync(string email, string code, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken);
}
