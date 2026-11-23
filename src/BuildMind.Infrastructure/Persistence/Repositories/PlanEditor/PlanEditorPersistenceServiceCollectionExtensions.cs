using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>Explicit M3 persistence composition. It is inactive unless the API development gate invokes it.</summary>
public static class PlanEditorPersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddM3RevisionHistoryPersistence(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        RefuseCompetingRegistration<IProjectAuthorizationPort>(services);
        RefuseCompetingRegistration<IPlanRevisionHistoryQueryPort>(services);

        // M1-M3-AUTH-V1.0 Option A: one fresh, owner-scoped authorization read adapter only.
        services.AddScoped<IProjectAuthorizationPort, ProjectOwnerAuthorizationPort>();
        services.AddScoped<IPlanRevisionHistoryQueryPort, MySqlPlanRevisionHistoryQuery>();
        return services;
    }

    private static void RefuseCompetingRegistration<TService>(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(TService)))
        {
            throw new InvalidOperationException(
                $"{typeof(TService).Name} is already registered; competing M3 adapters are not allowed.");
        }
    }
}
