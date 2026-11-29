using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.ArchitectRequests.Abstractions;
using BuildMind.Application.Features.Reports.Abstractions;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Infrastructure;

// Explicitly opt-in. No synthetic authorities, no automatic endpoint mapping and no migration on startup.
public static class M5ProductionComposition
{
    public static IServiceCollection AddM5ProductionComposition(this IServiceCollection services,
        IConfiguration config, bool authenticationEnabled)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);
        const string section = "M5:ProductionComposition:";
        var flag = config[section + "Enabled"];
        if (flag is null) return services;
        if (!bool.TryParse(flag, out var enabled)) throw new InvalidOperationException("Invalid M5 composition flag.");
        if (!enabled) return services;
        if (!authenticationEnabled || !bool.TryParse(config["Database:Enabled"], out var database) || !database)
            throw new InvalidOperationException("M5 composition requires real authentication and database access.");
        if (config[section + "ApprovedFingerprintProfile"] != M5C01PreparedCommand.FingerprintProfile ||
            string.IsNullOrWhiteSpace(config[section + "FingerprintApprovalReference"]))
            throw new InvalidOperationException("M5 atomic fingerprint contract approval is required.");

        // These are independent cross-member authorities, not values provided by an HTTP caller.
        // Check ALL prerequisites before altering registrations. They must be implemented and registered by the owner.
        RequireScoped<ICurrentUser>(services);
        RequireScoped<IM5PersistedAuthorityDependenciesCandidate>(services);
        RequireScoped<IM5CanonicalReportPolicy>(services);
        RequireScoped<IM5CanonicalArchitectPolicy>(services);
        RequireUnbound<IRequirementCatalogueProvider>(services);
        RequireUnbound<IM5C01AuthoritativeAtomicPort>(services);
        RequireUnbound<IM5JointRequirementsAuthorityCandidate>(services);
        RequireUnbound<IRequirementsApplicationService>(services);
        RequireUnbound<IRequirementsSectionApplicationService>(services);
        RequireUnbound<IReportRepository>(services);
        RequireUnbound<IArchitectRequestRepository>(services);
        RequireUnbound<IM5C01AuthorizedSnapshotReadPort>(services);
        RequireUnbound<IM5C01ValidatedRevisionPreparationPort>(services);
        var catalogue = M5ApprovedCatalogueProvider.Load(config);

        services.AddSingleton(catalogue);
        services.AddSingleton<IRequirementCatalogueProvider>(catalogue);
        services.AddM5CanonicalConfirmationPersistence();
        services.TryAddScoped<M5CanonicalRequirementsReader>();
        services.TryAddScoped<M5CanonicalAtomicRequirementsWriter>();
        services.AddScoped<IM5C01AuthoritativeAtomicPort, M5CatalogueBoundAtomicPort>();
        services.TryAddScoped<M5CanonicalRequirementsAuthority>();
        services.AddScoped<IM5JointRequirementsAuthorityCandidate, M5CatalogueBoundRequirementsAuthority>();
        services.TryAddScoped<M5JointRequirementsAuthorityCandidate>();
        services.AddScoped<IM5C01AuthorizedSnapshotReadPort, M5CanonicalSnapshotReadPort>();
        services.AddScoped<IM5C01ValidatedRevisionPreparationPort, M5CatalogueRevisionPreparation>();
        services.AddScoped<M5CanonicalRequirementsApplicationService>();
        services.AddScoped<IRequirementsApplicationService>(s => s.GetRequiredService<M5CanonicalRequirementsApplicationService>());
        services.AddScoped<IRequirementsSectionApplicationService>(s => s.GetRequiredService<M5CanonicalRequirementsApplicationService>());
        services.AddScoped<IReportRepository, M5CanonicalReportRepository>();
        services.AddScoped<IArchitectRequestRepository, M5CanonicalArchitectRequestRepository>();
        return services;
    }

    // The owning members supply actual, reviewed implementations at the composition root.
    // Registration is not a substitute for policy approval or persisted evidence.
    public static IServiceCollection AddM5TrustedAuthorities<TRequirements, TReport, TArchitect>(
        this IServiceCollection services)
        where TRequirements : class, IM5PersistedAuthorityDependenciesCandidate
        where TReport : class, IM5CanonicalReportPolicy
        where TArchitect : class, IM5CanonicalArchitectPolicy
    {
        ArgumentNullException.ThrowIfNull(services);
        // Validate every registration before adding any. A competing binding is an error.
        RequireUnbound<IM5PersistedAuthorityDependenciesCandidate>(services);
        RequireUnbound<IM5CanonicalReportPolicy>(services);
        RequireUnbound<IM5CanonicalArchitectPolicy>(services);
        if (typeof(TRequirements).IsAbstract || typeof(TReport).IsAbstract || typeof(TArchitect).IsAbstract)
            throw new InvalidOperationException("M5 policy implementations must be concrete.");
        services.AddScoped<IM5PersistedAuthorityDependenciesCandidate, TRequirements>();
        services.AddScoped<IM5CanonicalReportPolicy, TReport>();
        services.AddScoped<IM5CanonicalArchitectPolicy, TArchitect>();
        return services;
    }

    // Resolve the actual enabled graph in a fresh scope before listening for requests.
    // Constructors must not perform I/O or read a request principal. This is not a live DB check.
    public static async Task VerifyM5ProductionCompositionAsync(this IServiceProvider provider, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(config);
        var flag = config["M5:ProductionComposition:Enabled"];
        if (flag is null) return;
        if (!bool.TryParse(flag, out var enabled)) throw new InvalidOperationException("Invalid M5 composition flag.");
        if (!enabled) return;
        await using var scope = provider.CreateAsyncScope();
        var scoped = scope.ServiceProvider;
        var required = new[]
        {
            typeof(ICurrentUser), typeof(IM5PersistedAuthorityDependenciesCandidate),
            typeof(IM5CanonicalReportPolicy), typeof(IM5CanonicalArchitectPolicy),
            typeof(IRequirementCatalogueProvider), typeof(M5CanonicalConfirmationRepository),
            typeof(M5CanonicalRequirementsReader), typeof(M5CanonicalAtomicRequirementsWriter),
            typeof(IM5C01AuthoritativeAtomicPort), typeof(IM5JointRequirementsAuthorityCandidate),
            typeof(M5JointRequirementsAuthorityCandidate), typeof(IM5C01AuthorizedSnapshotReadPort),
            typeof(IM5C01ValidatedRevisionPreparationPort), typeof(IRequirementsApplicationService),
            typeof(IRequirementsSectionApplicationService), typeof(IReportRepository), typeof(IArchitectRequestRepository)
        };
        foreach (var contract in required)
        {
            try { _ = scoped.GetRequiredService(contract); }
            catch (Exception)
            {
                // Do not include configuration values or constructor exception messages in startup errors.
                throw new InvalidOperationException($"M5 enabled dependency graph cannot resolve {contract.Name}.");
            }
        }
    }

    private static void RequireScoped<T>(IServiceCollection services)
    {
        var matches = services.Where(d => d.ServiceType == typeof(T) && !d.IsKeyedService).ToArray();
        if (matches.Length != 1 || matches[0].Lifetime != ServiceLifetime.Scoped)
            throw new InvalidOperationException($"M5 composition requires exactly one trusted scoped {typeof(T).Name} registration.");
    }
    private static void RequireUnbound<T>(IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(T) && !d.IsKeyedService))
            throw new InvalidOperationException($"Conflicting M5 registration for {typeof(T).Name}.");
    }
}
