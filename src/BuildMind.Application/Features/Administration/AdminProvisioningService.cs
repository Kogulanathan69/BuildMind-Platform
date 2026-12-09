using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.Auth.DTOs;
using BuildMind.Application.Features.Auth.Validators;

namespace BuildMind.Application.Features.Administration;

/// <summary>
/// Narrow persistence port for the private operator provisioning of the very first ADMIN account. Implemented by the
/// administration store so the account, its ADMIN role and the audit event commit atomically.
/// </summary>
public interface IAdminProvisioningStore
{
    /// <summary>
    /// Creates an active, email-unverified account with the ADMIN role and a hash-chained audit event, in one transaction,
    /// only while no active admin exists. Codes: EMAIL_ALREADY_REGISTERED, ADMIN_ALREADY_EXISTS.
    /// </summary>
    Task<AdminResult<Guid>> ProvisionInitialAdminAsync(string email, string normalizedEmail, string passwordHash, CancellationToken token);
}

public enum AdminProvisioningOutcome { Created, InvalidEmail, InvalidPassword, EmailAlreadyRegistered, AdminAlreadyExists, Failed, NotAuthorized }

public sealed record AdminProvisioningResult(AdminProvisioningOutcome Outcome, Guid? UserId = null);

/// <summary>
/// Operator-only provisioning of the first administrator. It is deliberately not reachable over HTTP: the only caller is
/// the private operator command. It applies the same email and password rules as public registration, hashes with the
/// shared password hasher and never retains, logs or returns the plain password. Email verification is NOT bypassed: the
/// account is created unverified, so the usual verification-code step still applies at first sign-in.
/// </summary>
public sealed class AdminProvisioningService(IAdminProvisioningStore store, IPasswordHashService passwords)
{
    public async Task<AdminProvisioningResult> ProvisionInitialAdminAsync(string? email, string? password, CancellationToken token)
    {
        var candidate = new RegisterRequest { Email = email ?? string.Empty, Password = password ?? string.Empty };
        var validation = new RegisterRequestValidator().Validate(candidate);
        if (validation.Errors.Any(e => e.Field == "Email")) return new(AdminProvisioningOutcome.InvalidEmail);
        if (validation.Errors.Any(e => e.Field == "Password")) return new(AdminProvisioningOutcome.InvalidPassword);

        var trimmed = candidate.Email.Trim();
        var stored = await store.ProvisionInitialAdminAsync(trimmed, trimmed.ToUpperInvariant(), passwords.HashPassword(candidate.Password), token)
            .ConfigureAwait(false);
        if (stored.Status == AdminStatus.Success) return new(AdminProvisioningOutcome.Created, stored.Value);
        return stored.Code switch
        {
            "EMAIL_ALREADY_REGISTERED" => new(AdminProvisioningOutcome.EmailAlreadyRegistered),
            "ADMIN_ALREADY_EXISTS" => new(AdminProvisioningOutcome.AdminAlreadyExists),
            _ => new(AdminProvisioningOutcome.Failed),
        };
    }
}

/// <summary>The stored credential of an active administrator, used only to verify an authorizing operator.</summary>
public sealed record AdminCredential(Guid UserId, string PasswordHash);

/// <summary>Persistence port for provisioning ADMIN accounts after the first one exists.</summary>
public interface IAdditionalAdminProvisioningStore
{
    /// <summary>The credential of an ACTIVE account holding the ADMIN role, or null.</summary>
    Task<AdminCredential?> FindActiveAdminCredentialAsync(string normalizedEmail, CancellationToken token);

    /// <summary>
    /// Creates an active, email-unverified account with the ADMIN role and a hash-chained audit event attributed to the
    /// authorizing admin, in one transaction, only while that authorizer is still an active admin.
    /// Codes: EMAIL_ALREADY_REGISTERED, AUTHORIZER_NOT_ACTIVE_ADMIN.
    /// </summary>
    Task<AdminResult<Guid>> ProvisionAdditionalAdminAsync(Guid authorizerId, string email, string normalizedEmail, string passwordHash, CancellationToken token);
}

/// <summary>
/// Operator-only creation of further administrators. It is not reachable over HTTP and never promotes an existing
/// account. The operator at the terminal must also prove they are an existing active administrator by email and password,
/// so shell access alone is not enough to mint an admin; the audit event names that administrator as the actor.
/// A wrong password and an unknown or non-admin authorizer are indistinguishable. Email verification is not bypassed.
/// </summary>
public sealed class AdditionalAdminProvisioningService(IAdditionalAdminProvisioningStore store, IPasswordHashService passwords)
{
    public async Task<AdminProvisioningResult> ProvisionAsync(
        string? authorizerEmail, string? authorizerPassword, string? email, string? password, CancellationToken token)
    {
        var candidate = new RegisterRequest { Email = email ?? string.Empty, Password = password ?? string.Empty };
        var validation = new RegisterRequestValidator().Validate(candidate);
        if (validation.Errors.Any(e => e.Field == "Email")) return new(AdminProvisioningOutcome.InvalidEmail);
        if (validation.Errors.Any(e => e.Field == "Password")) return new(AdminProvisioningOutcome.InvalidPassword);

        var authorizer = (authorizerEmail ?? string.Empty).Trim();
        var credential = authorizer.Length == 0
            ? null
            : await store.FindActiveAdminCredentialAsync(authorizer.ToUpperInvariant(), token).ConfigureAwait(false);
        if (credential is null || string.IsNullOrEmpty(authorizerPassword)
            || !passwords.VerifyPassword(authorizerPassword, credential.PasswordHash))
            return new(AdminProvisioningOutcome.NotAuthorized);

        var trimmed = candidate.Email.Trim();
        var stored = await store.ProvisionAdditionalAdminAsync(
            credential.UserId, trimmed, trimmed.ToUpperInvariant(), passwords.HashPassword(candidate.Password), token).ConfigureAwait(false);
        if (stored.Status == AdminStatus.Success) return new(AdminProvisioningOutcome.Created, stored.Value);
        return stored.Code switch
        {
            "EMAIL_ALREADY_REGISTERED" => new(AdminProvisioningOutcome.EmailAlreadyRegistered),
            "AUTHORIZER_NOT_ACTIVE_ADMIN" => new(AdminProvisioningOutcome.NotAuthorized),
            _ => new(AdminProvisioningOutcome.Failed),
        };
    }
}
