using BuildMind.API.Routing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.API.Endpoints.PlanEditor;

/// <summary>Fail-closed composition for approved M3 development integration.</summary>
public static class PlanEditorFeatureRegistration
{
    public const string RevisionHistoryEnabledKey = "PlanEditor:RevisionHistory:Enabled";
    public const string CandidateMutationsEnabledKey =
    "PlanEditor:CandidateMutations:Enabled";
    private const string DatabaseEnabledKey = "Database:Enabled";

    /// <summary>
    /// Registers only the real, read-only Revision History graph. Production activation and candidate mutations
    /// remain disabled. The authentication flag must come from <c>AddM1AuthenticationApi</c> in the composition root.
    /// </summary>
    public static bool AddM3RevisionHistoryApi(
        this WebApplicationBuilder builder,
        bool m1AuthenticationEnabled)
    {
        ArgumentNullException.ThrowIfNull(builder);
        // Fail closed until the authoritative M4 atomic MySQL
// mutation adapter and approved dependencies are integrated.
if (builder.Configuration.GetValue<bool>(CandidateMutationsEnabledKey))
{
    throw new InvalidOperationException(
        "M3 candidate mutation API activation is not ready. " +
        "The approved M4 atomic MySQL mutation adapter and " +
        "cross-member integration must be completed first.");
}

        if (!builder.Configuration.GetValue<bool>(RevisionHistoryEnabledKey))
            return false;

        if (!builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "M3 Revision History activation is approved for Development only.");
        }

        if (!m1AuthenticationEnabled)
        {
            throw new InvalidOperationException(
                "M3 Revision History requires approved M1 authentication.");
        }

        if (!builder.Configuration.GetValue<bool>(DatabaseEnabledKey))
        {
            throw new InvalidOperationException(
                "M3 Revision History requires the M4 database adapters.");
        }

        builder.Services.AddM3RevisionHistoryPersistence();
        builder.Services.AddScoped<IPlanRevisionHistoryService, PlanRevisionHistoryService>();
        RegisterModuleOnce(builder.Services);
        return true;
    }

    private static void RegisterModuleOnce(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IApiEndpointModule)
                && descriptor.ImplementationType is not null
                && (descriptor.ImplementationType == typeof(PlanRevisionHistoryEndpointModule)
                    || descriptor.ImplementationType == typeof(PlanEditorEndpointModule))))
        {
            throw new InvalidOperationException(
                "An M3 Plan Editor endpoint module is already registered; use exactly one registration path.");
        }

        services.AddSingleton<IApiEndpointModule, PlanRevisionHistoryEndpointModule>();
    }
}
