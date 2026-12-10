using BuildMind.Application.Features.Auth.Abstractions;

namespace BuildMind.Application.Features.Administration;

/// <summary>Client area a signed-in user lands on after the single shared login page.</summary>
public static class AccessHomeAreas
{
    public const string Admin = "ADMIN";
    public const string Staff = "STAFF";
    public const string Architect = "ARCHITECT";
    public const string Customer = "CUSTOMER";
}

/// <summary>
/// The caller's own access view for client routing (<c>GET /api/v1/users/me/access</c>). It is read fresh from the
/// database on each call and is a UI hint only: every privileged endpoint still checks access server-side.
/// </summary>
/// <param name="Roles">Active roles (ADMIN, STAFF, ARCHITECT), ordinal-sorted. Empty for a customer or an inactive account.</param>
/// <param name="Modules">Modules the caller may view: every module for an admin, assigned modules for staff, else empty.</param>
/// <param name="MustChangePassword">True while a temporary password has to be rotated.</param>
/// <param name="HomeArea">One of <see cref="AccessHomeAreas"/>; precedence ADMIN, STAFF, ARCHITECT, CUSTOMER.</param>
public sealed record AccessProfile(
    Guid UserId,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Modules,
    bool MustChangePassword,
    string HomeArea)
{
    public static AccessProfile Build(Guid userId, PrincipalContext? principal, UserSecurityState? security)
    {
        var mustChangePassword = security?.MustChangePassword == true;
        if (principal is null || !principal.IsActive)
        {
            return new AccessProfile(userId, [], [], mustChangePassword, AccessHomeAreas.Customer);
        }

        var roles = principal.Roles
            .Where(PrincipalRoles.All.Contains)
            .Order(StringComparer.Ordinal)
            .ToArray();

        IReadOnlyList<string> modules = principal.IsAdmin
            ? AdminModules.All.Order(StringComparer.Ordinal).ToArray()
            : principal.IsStaff
                ? principal.StaffModules.Where(AdminModules.All.Contains).Order(StringComparer.Ordinal).ToArray()
                : [];

        var home = principal.IsAdmin ? AccessHomeAreas.Admin
            : principal.IsStaff ? AccessHomeAreas.Staff
            : principal.IsArchitect ? AccessHomeAreas.Architect
            : AccessHomeAreas.Customer;

        return new AccessProfile(userId, roles, modules, mustChangePassword, home);
    }
}
