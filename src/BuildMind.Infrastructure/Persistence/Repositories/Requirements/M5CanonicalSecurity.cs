using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal static class M5CanonicalSecurity
{
    internal static async Task<bool> CheckSessionAsync(BuildMindDbContext context, ICurrentUser user, Guid actor, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("ReadCommitted transaction required.");
        if (!user.IsAuthenticated || user.UserId != actor || actor == Guid.Empty || user.SessionVersion is not > 0 || user.GetRequiredUserId() != actor) return false;
        var account = (await context.Database.SqlQuery<SessionRow>($"""
            SELECT is_active AS IsActive, token_version AS TokenVersion FROM users WHERE id={actor} FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
        return account is not null && account.IsActive && account.TokenVersion == user.SessionVersion;
    }
    internal static async Task<bool> LockAsync(BuildMindDbContext context, ICurrentUser user, ProjectAuthorizationSnapshot scope, CancellationToken ct)
    {
        if (!user.IsAuthenticated || user.UserId != scope.ActorId || user.SessionVersion is not > 0) return false;
        return await new ProjectMutationAuthorization(context).LockAndCheckAsync(scope.ProjectId, scope.ActorId, scope.Version.Value, ct)
            && await CheckSessionAsync(context, user, scope.ActorId, ct);
    }
    private sealed class SessionRow { public bool IsActive { get; set; } public long TokenVersion { get; set; } }
}
