using BuildMind.Application.Features.Land.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Application.Features.Land;

public static class LandApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddLandApplication(
        this IServiceCollection services)
    {
        services.TryAddScoped<LandRevisionService>();
        services.TryAddScoped<LandGeometryValidationService>();
        services.TryAddScoped<LandBoundaryEditService>();
        services.TryAddScoped<LandConfirmationService>();
        return services;
    }
}
