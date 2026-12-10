using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Planning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Infrastructure.CaptainIntegration;

public sealed record M5RuntimeResult(string Status, string ReadinessStatus = "Incomplete",
    RequirementRevisionDto? RequirementsSnapshot = null, long? AuthorizationVersion = null,
    Guid? ConfirmationId = null, Guid? LandRevisionId = null);

public interface IM5RuntimeAuthority
{
    Task<M5RuntimeResult> GetAsync(Guid projectId, Guid? revisionId, CancellationToken token);
    Task<M5RuntimeResult> ConfirmAsync(Guid projectId, Guid revisionId, Guid confirmationId, CancellationToken token);
    Task<M5RuntimeResult> RevokeAsync(Guid projectId, Guid revisionId, Guid confirmationId, Guid operationId, CancellationToken token);
}

public static class M5RuntimeRegistration
{
    public const string EnabledKey = "M5:RuntimeAuthority:Enabled";
    public static IServiceCollection AddM5RuntimeAuthority(this IServiceCollection services)
    {
        services.TryAddScoped<M5RuntimeAuthority>();
        services.TryAddScoped<IM5RuntimeAuthority>(sp => sp.GetRequiredService<M5RuntimeAuthority>());
        return services;
    }
}

// All consumer checks occur in the caller's existing transaction. No new competing receipt or report table.
internal sealed class M5RuntimeAuthority(BuildMindDbContext context, TransactionRunner transactions,
    IProjectAuthorizationPort authorization, ICurrentUser user, IRequirementCatalogueProvider catalogues) : IM5RuntimeAuthority
{
    public Task<M5RuntimeResult> GetAsync(Guid projectId, Guid? revisionId, CancellationToken token) =>
        ExecuteAsync(projectId, revisionId, Guid.Empty, Guid.Empty, 0, token);
    public Task<M5RuntimeResult> ConfirmAsync(Guid projectId, Guid revisionId, Guid confirmationId, CancellationToken token) =>
        ExecuteAsync(projectId, revisionId, confirmationId, Guid.Empty, 1, token);
    public Task<M5RuntimeResult> RevokeAsync(Guid projectId, Guid revisionId, Guid confirmationId, Guid operationId, CancellationToken token) =>
        ExecuteAsync(projectId, revisionId, confirmationId, operationId, 2, token);

    private async Task<M5RuntimeResult> ExecuteAsync(Guid project, Guid? revision, Guid id, Guid op, int action, CancellationToken token)
    {
        if (!user.IsAuthenticated || user.UserId is not { } actor || user.SessionVersion is not > 0)
            return new("Unauthenticated");
        if (project == Guid.Empty || revision == Guid.Empty || (action != 0 && (revision is null || id == Guid.Empty))
            || (action == 2 && op == Guid.Empty)) return new("Invalid");
        var access = await authorization.AuthorizeOwnerAsync(project, actor, token);
        if (access.Status != ProjectAuthorizationStatus.Authorized || access.Snapshot is not { } scope
            || scope.ProjectId != project || scope.ActorId != actor || !scope.Version.IsValid) return new("Denied");
        return await transactions.ExecuteAsync(inner => ObserveLockedAsync(scope, revision, id, op, action, inner), token);
    }

    internal async Task<bool> IsReadyLockedAsync(Guid project, Guid actor, long version, Guid revision, Guid land, CancellationToken token)
    {
        if (land == Guid.Empty || revision == Guid.Empty || user.UserId != actor || !user.IsAuthenticated || user.SessionVersion is not > 0)
            return false;
        var result = await ObserveLockedAsync(new(project, actor, new AuthorizationVersion(version)), revision, Guid.Empty, Guid.Empty, 0, token);
        return result.ReadinessStatus == "Ready" && result.LandRevisionId == land;
    }

    private async Task<M5RuntimeResult> ObserveLockedAsync(ProjectAuthorizationSnapshot scope, Guid? revision,
        Guid id, Guid op, int action, CancellationToken token)
    {
        if (!user.IsAuthenticated || user.UserId != scope.ActorId || user.SessionVersion is not { } session || session <= 0
            || !await new ProjectMutationAuthorization(context).LockAndCheckAsync(scope.ProjectId, scope.ActorId, scope.Version.Value, token, session))
            return new("Denied");
        var head = await context.Set<RequirementHeadRecord>().AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == scope.ProjectId, token);
        if (head is null) return new("Missing");
        var expected = revision ?? head.CurrentRevisionId;
        var applicable = await new M5ApplicableRequirementsCandidate(context).VerifyAsync(scope, expected, token);
        if (applicable.Status != M5ApplicableRequirementsStatus.Current || applicable.Snapshot is not { } snapshot)
            return new(applicable.Status.ToString());
        var dto = new RequirementRevisionDto(snapshot);
        var repo = new M5CanonicalConfirmationRepository(context, user);
        // Revocation must remain possible even when the catalogue has been retired or is unavailable.
        if (action == 2)
        {
            var revoked = await repo.RevokeAsync(scope, session, expected, id, op, token);
            return new(revoked.Status.ToString(), "Incomplete", dto, scope.Version.Value);
        }
        var catalogue = await catalogues.GetForProjectAsync(scope.ProjectId, token);
        if (catalogue is null || !catalogue.DesignMethodPolicyAvailable)
            return new("PolicyUnavailable", "Unavailable", dto, scope.Version.Value);
        var request = new SaveRequirementsRequest(dto.RevisionId, dto.CatalogueVersion, dto.FloorCount,
            dto.GroundFloorRooms, dto.AdditionalSpaces, dto.Relationships, dto.DesignMethod);
        var validation = RequirementContractValidator.Validate(request, catalogue);
        if (validation.Status == RequirementValidationStatus.PolicyUnavailable)
            return new("PolicyUnavailable", "Unavailable", dto, scope.Version.Value);
        if (validation.Status != RequirementValidationStatus.Valid || dto.SchemaVersion != catalogue.SchemaVersion)
            return new("InvalidRequirements", "Incomplete", dto, scope.Version.Value);
        // Read land before mutating confirmation, so a failed dependency cannot yield a partial write.
        var land = await context.Set<LandRevisionRecord>().AsNoTracking().Where(x => x.ProjectId == scope.ProjectId)
            .OrderByDescending(x => x.RevisionNumber).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token);
        var confirmation = action == 1
            ? await repo.ConfirmAsync(scope, session, expected, id, token)
            : await repo.ReadAsync(scope, session, expected, token);
        if (confirmation.Status == M5ConfirmationStatus.Denied) return new("Denied");
        var ready = confirmation.Status == M5ConfirmationStatus.Confirmed && land is not null;
        return new(confirmation.Status == M5ConfirmationStatus.Missing ? "Unconfirmed" : confirmation.Status.ToString(),
            ready ? "Ready" : "Incomplete", dto, scope.Version.Value, confirmation.Observation?.ConfirmationId, land);
    }
}
