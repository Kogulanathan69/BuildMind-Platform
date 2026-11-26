using BuildMind.Application.Features.Land.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Integration.Land;
using BuildMind.Infrastructure.Persistence.Repositories.Land;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Infrastructure.Persistence;

public static class LandInfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddLandInfrastructure(
        this IServiceCollection services)
    {
        services.TryAddScoped<ILandRevisionRepository, LandRevisionRepository>();
        services.TryAddScoped<ILandConfirmationRepository, LandConfirmationRepository>();
        services.TryAddScoped<ILandGeometryValidator, PythonLandGeometryValidator>();
        services.TryAddScoped<IConfirmedLandRevisionPort, ConfirmedLandRevisionProvider>();

        return services;
    }
}
