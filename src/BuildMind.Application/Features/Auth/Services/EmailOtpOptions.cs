namespace BuildMind.Application.Features.Auth.Services;

public sealed class EmailOtpOptions
{
    public const string SectionName = "Authentication:EmailOtp";
    public bool Enabled { get; init; }
}