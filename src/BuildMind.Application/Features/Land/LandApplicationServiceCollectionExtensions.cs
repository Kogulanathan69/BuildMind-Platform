using BuildMind.Application.Features.Land.Services;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Application.Features.Land;

public static class LandApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddLandApplication(
        this IServiceCollection services)
    {
        services.TryAddScoped<IProjectOwnershipGate, ProjectOwnershipGate>();
        services.TryAddScoped<LandRevisionService>();
        services.TryAddScoped<LandGeometryValidationService>();
        services.TryAddScoped<LandBoundaryEditService>();
        services.TryAddScoped<LandConfirmationService>();
        return services;
    }
}
