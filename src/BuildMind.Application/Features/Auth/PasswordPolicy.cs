using System.Diagnostics.CodeAnalysis;

namespace BuildMind.Application.Features.Auth;

/// <summary>Shared credential length boundaries enforced across registration, password recovery, email OTP, and password updates.</summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 15;
    public const int LoginMaxLength = 128;
    public const string LengthErrorMessage = "Password must contain 8 to 15 characters.";

    public static bool IsValidLength([NotNullWhen(true)] string? password) =>
        password is { Length: >= MinLength and <= MaxLength };
}
