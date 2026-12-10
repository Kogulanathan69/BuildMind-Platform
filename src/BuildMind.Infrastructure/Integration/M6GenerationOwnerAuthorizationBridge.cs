using BuildMind.Application.Features.Generation.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// Adapts the canonical M1/M3 project-owner authorization port to the M6 generation port.
/// This layer does not authenticate users, query a competing project table, or mint authority.
/// A trusted ICurrentUser provides the actor to the application orchestrator.
/// </summary>
public sealed class M6GenerationOwnerAuthorizationBridge(IProjectAuthorizationPort projectAuthorization)
    : IGenerationAuthorizationPort
{
    private readonly IProjectAuthorizationPort _projectAuthorization =
        projectAuthorization ?? throw new ArgumentNullException(nameof(projectAuthorization));

    public async Task<GenerationAuthorizationResult> AuthorizeOwnerAsync(
        Guid projectId,
        Guid authenticatedActorId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || authenticatedActorId == Guid.Empty)
            return Denied();

        // A fresh authoritative read, with its own revocation/version semantics, must be
        // provided by M1/M4's canonical authorization port. Do not cache this result.
        var authority = await _projectAuthorization.AuthorizeOwnerAsync(
            projectId, authenticatedActorId, cancellationToken).ConfigureAwait(false);

        if (authority is not { Status: ProjectAuthorizationStatus.Authorized, Snapshot: { } snapshot } ||
            snapshot.ProjectId != projectId ||
            snapshot.ActorId != authenticatedActorId ||
            !snapshot.Version.IsValid)
        {
            return Denied();
        }

        return new GenerationAuthorizationResult(
            GenerationAuthorizationStatus.Authorized,
            new GenerationAuthorizationSnapshot(snapshot.ProjectId, snapshot.ActorId, snapshot.Version.Value));
    }

    private static GenerationAuthorizationResult Denied() =>
        new(GenerationAuthorizationStatus.Denied);
}

/// <summary>
/// Explicit, opt-in D05 authorization composition. Do not call this until exactly one
/// canonical M1/M3 project-owner port has been registered and its trusted session
/// boundary is active. The generation orchestrator and endpoints are NOT registered here.
/// </summary>
public static class M6GenerationOwnerAuthorizationRegistration
{
    public static IServiceCollection AddM6GenerationOwnerAuthorizationBridge(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var canonicalCount = services.Count(d => d.ServiceType == typeof(IProjectAuthorizationPort));
        if (canonicalCount != 1)
            throw new InvalidOperationException(
                "M6 generation authorization requires exactly one canonical project-owner authorization port.");

        if (services.Any(d => d.ServiceType == typeof(IGenerationAuthorizationPort)))
            throw new InvalidOperationException(
                "M6 generation authorization port is already registered; competing providers are not allowed.");

        services.AddScoped<IGenerationAuthorizationPort, M6GenerationOwnerAuthorizationBridge>();
        return services;
    }
}
