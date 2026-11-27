using BuildMind.Application.Features.Land.Abstractions;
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
        return services;
    }
}
