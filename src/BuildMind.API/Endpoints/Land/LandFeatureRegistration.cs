using BuildMind.API.Routing;
using BuildMind.Application.Features.Land;
using BuildMind.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.API.Endpoints.Land;

public static class LandFeatureRegistration
{
    public static IServiceCollection AddLandFeature(
        this IServiceCollection services)
    {
        services.AddLandApplication();
        services.AddLandInfrastructure();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IApiEndpointModule, LandEndpointModule>());

        return services;
    }
}
