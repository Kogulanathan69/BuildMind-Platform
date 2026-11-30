using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// Explicit opt-in adapter registration. This does NOT register an API endpoint,
/// candidate resolver, authority implementation, Python service or migration.
/// M3/M4 must first register the approved authoritative resolver/reader.
/// </summary>
public static class M6TrustedValidationServiceCollectionExtensions
{
    public static IServiceCollection AddM6TrustedValidationAdapters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Count(descriptor =>
                descriptor.ServiceType == typeof(IM6TrustedValidationAuthority)) != 1)
            throw new InvalidOperationException(
                "Exactly one approved IM6TrustedValidationAuthority registration is required.");
        if (services.All(descriptor => descriptor.ServiceType != typeof(TimeProvider)))
            throw new InvalidOperationException("An approved TimeProvider registration is required.");
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ICandidateValidationEvidenceSource)
            || descriptor.ServiceType == typeof(IPlanValidationEvidenceVerifier)
            || descriptor.ServiceType == typeof(M6TrustedValidationAdapter)))
            throw new InvalidOperationException("Competing validation adapters are not permitted.");

        services.AddScoped<M6TrustedValidationAdapter>();
        services.AddScoped<ICandidateValidationEvidenceSource>(provider =>
            provider.GetRequiredService<M6TrustedValidationAdapter>());
        services.AddScoped<IPlanValidationEvidenceVerifier>(provider =>
            provider.GetRequiredService<M6TrustedValidationAdapter>());
        return services;
    }
}
