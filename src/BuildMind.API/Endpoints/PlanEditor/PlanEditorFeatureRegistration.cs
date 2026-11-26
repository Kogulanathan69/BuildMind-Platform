using BuildMind.API.Routing;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.API.Endpoints.PlanEditor;

/// <summary>Fail-closed composition for approved M3 development integration.</summary>
public static class PlanEditorFeatureRegistration
{
    public const string RevisionHistoryEnabledKey = "PlanEditor:RevisionHistory:Enabled";
    public const string CandidateRejectEnabledKey =
        "PlanEditor:CandidateReject:Enabled";
    private const string DatabaseEnabledKey = "Database:Enabled";

    /// <summary>
    /// Registers the real Revision History graph and, only under its separate Development gate,
    /// the promoted Candidate Reject operation. The authentication flag must come from
    /// <c>AddM1AuthenticationApi</c> in the composition root.
    /// </summary>
    public static bool AddM3RevisionHistoryApi(
        this WebApplicationBuilder builder,
        bool m1AuthenticationEnabled)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var revisionHistoryEnabled =
            builder.Configuration.GetValue<bool>(RevisionHistoryEnabledKey);
        var candidateRejectEnabled =
            builder.Configuration.GetValue<bool>(CandidateRejectEnabledKey);
        if (!revisionHistoryEnabled && !candidateRejectEnabled)
            return false;

        if (candidateRejectEnabled && !revisionHistoryEnabled)
        {
            throw new InvalidOperationException(
                "Candidate Reject requires the approved Revision History endpoints to remain enabled.");
        }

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
        if (candidateRejectEnabled)
            builder.Services.AddM3CandidateRejectPersistence();
        RegisterModuleOnce(builder.Services, candidateRejectEnabled);
        return true;
    }

    private static void RegisterModuleOnce(
        IServiceCollection services,
        bool candidateRejectEnabled)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IApiEndpointModule)
                && descriptor.ImplementationType is not null
                && (descriptor.ImplementationType == typeof(PlanRevisionHistoryEndpointModule)
                    || descriptor.ImplementationType == typeof(PlanEditorEndpointModule)
                    || descriptor.ImplementationType == typeof(CandidateRejectEndpointModule))))
        {
            throw new InvalidOperationException(
                "An M3 Plan Editor endpoint module is already registered; use exactly one registration path.");
        }

        if (candidateRejectEnabled)
            services.AddSingleton<IApiEndpointModule, CandidateRejectEndpointModule>();
        else
            services.AddSingleton<IApiEndpointModule, PlanRevisionHistoryEndpointModule>();
    }
}
