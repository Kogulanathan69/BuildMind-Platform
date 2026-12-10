using Microsoft.Extensions.DependencyInjection.Extensions;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Endpoints.Requirements;
using BuildMind.API.Endpoints.Planning;
using BuildMind.API.Endpoints.Survey;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Administration;
using BuildMind.API.Routing;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Services;
using BuildMind.Infrastructure.CaptainIntegration;

namespace BuildMind.API.Composition;

/// <summary>
/// Captain local-integration profile: a Development-only composition that registers implemented features whose
/// normal-host activation is still pending approval. Production activation is NOT approved.
/// </summary>
/// <remarks>
/// Guards (all fail closed at start-up):
/// <list type="bullet">
/// <item>off unless <see cref="EnabledKey"/> is true;</item>
/// <item>refused outside the Development environment;</item>
/// <item>refused unless M1 JWT authentication is active (which in turn requires the database);</item>
/// <item>every protected write uses the ratified project-row lock with an owner and authorization-version
/// re-check.</item>
/// </list>
/// The existing per-feature gates (for example <c>AddIsolatedRequirementsFeature</c>, which is Testing-only) are
/// unchanged and not used by this profile.
/// </remarks>
public static class CaptainLocalIntegration
{
    public const string EnabledKey = "CaptainIntegration:Enabled";
    public const string CandidateLifetimeKey = "CaptainIntegration:CandidateLifetimeMinutes";

    /// <returns>True when the profile was registered.</returns>
    public static bool AddCaptainLocalIntegration(this WebApplicationBuilder builder, bool authenticationEnabled)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Configuration.GetValue<bool>(EnabledKey))
            return false;

        if (!builder.Environment.IsDevelopment())
            throw new InvalidOperationException(
                "The Captain local-integration profile is restricted to Development; production activation is not approved.");
        if (!authenticationEnabled)
            throw new InvalidOperationException(
                $"{EnabledKey} requires end-user authentication (Authentication:Enabled); protected features are never anonymous.");

        var services = builder.Services;
        services.AddCaptainIntegrationInfrastructure();
        if (builder.Configuration.GetValue<bool>(M5RuntimeRegistration.EnabledKey))
        {
            services.AddM5RuntimeAuthority();
            services.AddScoped<M5GenerationCurrentUser>();
            services.Replace(ServiceDescriptor.Scoped<BuildMind.Application.Abstractions.ICurrentUser>(sp => sp.GetRequiredService<M5GenerationCurrentUser>()));
            services.AddSingleton<IApiEndpointModule, M5AuthorityEndpointModule>();
        }

        // Require the fresh authorization port for Captain reads and the protected repository for writes.
        services.AddScoped<RequirementRevisionReader>();
        services.AddScoped<IRequirementMutationCoordinator, RequirementMutationCoordinator>();
        services.AddScoped<ValidatedRequirementRevisionWriter>();
        services.AddScoped<IRequirementsApplicationService>(sp => ActivatorUtilities.CreateInstance<RequirementsApplicationService>(
            sp, sp.GetRequiredService<IProjectAuthorizationPort>()));
        services.AddScoped<IRequirementsSectionApplicationService, RequirementsSectionApplicationService>();
        services.AddScoped<RequirementsCatalogueReadService>();
        services.AddSingleton<IApiEndpointModule, RequirementsCatalogueEndpointModule>();
        services.AddSingleton<IApiEndpointModule, RequirementsEndpointModule>();
        services.AddSingleton<IApiEndpointModule, RequirementsSectionsEndpointModule>();

        // M2 survey upload and status (existing services and module).
        services.AddSurveyFeature();

        // Captain planning: land boundary, generation jobs (sync + async 202 queue), saving a candidate as a plan.
        services.AddSingleton<IGenerationJobQueue, ChannelGenerationJobQueue>();
        services.AddScoped<PlanningAccess>();
        services.AddScoped<LandService>();
        services.AddScoped<GenerationService>();
        services.AddScoped<PlanSaveService>();
        services.AddScoped<PlanCurrencyService>();
        services.AddHostedService<GenerationJobHostedService>();
        // V3 plans, edits, refinement and server-side artifacts (WP09-WP13); STATUS: IMPLEMENTED_UNVERIFIED.
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.V3.PlanV3EndpointModule>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.V3.RuleReviewV3EndpointModule>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.V3.CustomerV3EndpointModule>();
        services.AddHostedService<ArtifactJobHostedService>();
        // V3 AI refinement: the existing authorized OpenAI-compatible client and keys; inactive unless
        // CaptainIntegration:AiEdit:BaseUrl is configured (the rule interpreter is then the labelled fallback).
        // WP17: the AI refinement provider. "deterministic-test" is the local, credential-free provider used for
        // development and integration testing; any other setting uses the configured OpenAI-compatible endpoint,
        // which stays inactive until BaseUrl is set. Both are time-bounded: a provider that does not answer in its
        // budget is unavailable, and refinement falls back to the labelled rule-based interpreter.
        services.AddScoped<BuildMind.Application.Features.V3.IV3AiProposalProvider>(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            var seconds = configuration.GetValue<double?>("CaptainIntegration:AiEdit:TimeoutSeconds") ?? 20d;
            BuildMind.Application.Features.V3.IV3AiProposalProvider inner =
                string.Equals(configuration["CaptainIntegration:AiEdit:Provider"], "deterministic-test", StringComparison.OrdinalIgnoreCase)
                    ? new BuildMind.Application.Features.V3.DeterministicV3ProposalProvider()
                    : new BuildMind.Infrastructure.CaptainIntegration.V3.OpenAiCompatibleV3ProposalProvider(
                        provider.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAiCompatibleEditProposalPort.ClientName),
                        configuration);
            return new BuildMind.Application.Features.V3.TimeBoundedV3ProposalProvider(inner,
                TimeSpan.FromSeconds(Math.Clamp(seconds, 1d, 120d)));
        });
        // Evidence modes: none / synthetic-fixture (policy) / rag-constraints (existing M7 contract, fail closed).
        services.AddSingleton<PolicyRegulatoryEvidenceProvider>();
        services.AddScoped<IRegulatoryEvidenceProvider, RagRegulatoryEvidenceProvider>();
        services.AddSingleton<IApiEndpointModule, PlanningEndpointModule>();

        // M3 plan editor (existing services and module): revision history, edit candidates (create/apply/reject),
        // plus the Captain plan list/read and final confirmation routes. Time is truncated to microseconds because the
        // M3 services compare stored timestamps exactly and MySQL datetime(6) keeps microseconds.
        var candidateMinutes = builder.Configuration.GetValue<int?>(CandidateLifetimeKey) ?? 30;
        if (candidateMinutes is < 1 or > 24 * 60)
            throw new InvalidOperationException($"{CandidateLifetimeKey} must be between 1 and 1440 minutes.");
        services.AddScoped(provider => new CandidatePreviewService(
            provider.GetRequiredService<IProjectOwnershipGate>(), provider.GetRequiredService<IPlanRevisionStore>(),
            provider.GetRequiredService<IApplicableInputRevisionSource>(), provider.GetRequiredService<IConfirmedLandRevisionPort>(),
            provider.GetRequiredService<IAuthorizedRequirementRevisionPort>(), provider.GetRequiredService<IPlanEditorComputeClient>(),
            provider.GetRequiredService<ICandidateValidationEvidenceSource>(), provider.GetRequiredService<IPlanValidationEvidenceVerifier>(),
            provider.GetRequiredService<ICandidatePreviewStore>(), provider.GetRequiredService<ICandidatePreviewTransaction>(),
            new MicrosecondTimeProvider(provider.GetRequiredService<TimeProvider>()), TimeSpan.FromMinutes(candidateMinutes)));
        services.AddScoped<IEditValidationApplicationFacade, EditValidationApplicationFacade>();
        services.AddScoped<ITrustedCandidateActionFacade, TrustedCandidateActionFacade>();
        services.AddScoped(provider => new FinalPlanConfirmationService(
            provider.GetRequiredService<IProjectOwnershipGate>(), provider.GetRequiredService<IPlanRevisionStore>(),
            provider.GetRequiredService<IApplicableInputRevisionSource>(), provider.GetRequiredService<IValidationFreshnessPolicy>(),
            provider.GetRequiredService<IFinalConfirmationTransaction>(), provider.GetRequiredService<IConfirmedPlanSnapshotSink>(),
            new MicrosecondTimeProvider(provider.GetRequiredService<TimeProvider>())));
        services.AddSingleton<IApiEndpointModule, PlanEditorEndpointModule>();
        services.AddSingleton<IApiEndpointModule, PlanLifecycleEndpointModule>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.Planning.PlanCurrencyEndpointModule>();

        // Phase 6: existing M5 report generation/read and architect workflow candidates over Captain boundaries.
        services.AddScoped(provider => new BuildMind.Application.Features.Reports.Services.ReportGenerationCandidate(
            provider.GetRequiredService<BuildMind.Application.Features.Reports.Services.IReportGenerationBoundaryCandidate>(),
            provider.GetRequiredService<BuildMind.Application.Features.Reports.Services.IPreliminaryReportRenderer>()));
        services.AddScoped(provider => new BuildMind.Application.Features.Reports.Services.ReportReadCandidate(
            provider.GetRequiredService<BuildMind.Application.Features.Reports.Services.IReportReadBoundaryCandidate>()));
        services.AddScoped(provider => new BuildMind.Application.Features.ArchitectRequests.Services.ArchitectWorkflowCandidate(
            provider.GetRequiredService<BuildMind.Application.Features.ArchitectRequests.Services.IArchitectWorkflowBoundaryCandidate>(),
            new MicrosecondTimeProvider(provider.GetRequiredService<TimeProvider>())));
        services.AddSingleton<IApiEndpointModule, DeliverablesEndpointModule>();

        // V3 register completion: extraction results, land validate/confirm, alternatives/select, create plan, edit
        // validation (no persistence), server-validated version save, confirm alias, AI proposals (no provider), reports list.
        services.AddScoped<PlanVersionService>();
        services.AddScoped<SurveyReviewService>();
        services.AddScoped<SurveyFieldReviewService>();
        services.AddScoped<ProjectLocationService>();
        services.AddScoped<SurveyBoundaryDraftService>();
        services.AddScoped<SurveyLocationService>();
        services.AddSingleton<IApiEndpointModule, SurveyIntelligenceEndpointModule>();
        services.AddScoped<AiEditOrchestrationService>();
        // Conversational Design Assistant: the LLM only interprets the message (Assistant:Enabled), reusing the AiEdit provider
        // settings and key file; every proposal still goes through the existing rule engine and validation.
        services.AddScoped(provider => new BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantLlmClient(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAiCompatibleEditProposalPort.ClientName),
            provider.GetRequiredService<IConfiguration>(),
            provider.GetRequiredService<ILogger<BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantLlmClient>>()));
        services.AddScoped<BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantTurnService>();
        services.AddScoped<BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantGuideService>();
        services.AddScoped(provider => new BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantVoiceClient(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAiCompatibleEditProposalPort.ClientName),
            provider.GetRequiredService<IConfiguration>(),
            provider.GetRequiredService<ILogger<BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantVoiceClient>>()));
        services.AddSingleton<BuildMind.Infrastructure.CaptainIntegration.Assistant.AssistantVoiceUsage>();
        services.AddSingleton<IApiEndpointModule, AssistantVoiceEndpointModule>();
        services.AddSingleton<IApiEndpointModule, V3RouteCompletionEndpointModule>();
        services.AddSingleton<IApiEndpointModule, CaptainCompletionEndpointModule>();

        // Internal mTLS to python-services (Python client only; the protected RAG client is unchanged, STEP 8B).
        if (InternalMtls.IsConfigured(builder.Configuration))
            services.AddHttpClient<BuildMind.Infrastructure.Integration.PythonServiceClient>()
                .ConfigurePrimaryHttpMessageHandler(provider => InternalMtls.CreatePythonHandler(provider.GetRequiredService<IConfiguration>()));
        // API -> rag-service over the same internal mTLS trust (server CA only, hostname check, client certificate) when
        // the RAG base address is https. A plain-http RAG address keeps the token-only transport (no silent downgrade:
        // an https address always gets this handler).
        if (InternalMtls.IsConfigured(builder.Configuration)
            && (builder.Configuration["Services:Rag:BaseUrl"] ?? "").StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            services.AddHttpClient<BuildMind.Infrastructure.Integration.RagServiceClient>()
                .ConfigurePrimaryHttpMessageHandler(provider => InternalMtls.CreatePythonHandler(provider.GetRequiredService<IConfiguration>()));

        // LLM provider transport (OpenAI-compatible; local llama.cpp in Development). No proxy, no redirects, no logging.
        services.AddHttpClient(OpenAiCompatibleEditProposalPort.ClientName)
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5),
                AutomaticDecompression = System.Net.DecompressionMethods.None,
            })
            .RemoveAllLoggers();
        if (builder.Configuration["CaptainIntegration:AiEdit:Provider"] == "openai-compatible")
            services.Replace(ServiceDescriptor.Scoped<BuildMind.Application.Features.PlanEditor.Integration.IAiEditProposalPort>(provider =>
                new RecordingAiEditProposalPort(
                    new OpenAiCompatibleEditProposalPort(provider.GetRequiredService<BuildMind.Application.Features.PlanEditor.Versioning.IPlanRevisionStore>(),
                        provider.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAiCompatibleEditProposalPort.ClientName),
                        provider.GetRequiredService<IConfiguration>(), provider.GetRequiredService<ILogger<OpenAiCompatibleEditProposalPort>>()),
                    provider.GetRequiredService<AiProposalRejectionContext>())));

        // Admin and delegated staff (proposed Captain-local role model; privileges read fresh per request).
        services.AddScoped<StaffInvitationService>();
        // Private operator provisioning of the first ADMIN (CLI only; no HTTP endpoint).
        services.AddScoped<IAdminProvisioningStore>(sp => (IAdminProvisioningStore)sp.GetRequiredService<IAdministrationStore>());
        services.AddScoped<AdminProvisioningService>();
        services.AddScoped<IAdditionalAdminProvisioningStore>(sp => (IAdditionalAdminProvisioningStore)sp.GetRequiredService<IAdministrationStore>());
        services.AddScoped<AdditionalAdminProvisioningService>();
        services.AddScoped<AccountSecurityService>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.Administration.AccountSecurityEndpointModule>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.Administration.AdministrationEndpointModule>();
        services.AddHostedService<AdminBootstrapHostedService>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.Administration.PortalEndpointModule>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.Planning.EntitlementEndpointModule>();
        services.AddSingleton<IApiEndpointModule, BuildMind.API.Endpoints.Regulations.RegulationExtractionEndpointModule>();
        services.TryAddSingleton(provider => new WorkerStatusRegistry(provider.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddHostedService<OutboxHostedService>();
        // SMTP delivery (loopback-only unless explicitly allowed) replaces the non-delivering recovery sender.
        if (!string.IsNullOrWhiteSpace(builder.Configuration["CaptainIntegration:Email:SmtpHost"]))
            services.UseCaptainSmtpForPasswordRecovery();

        // Durable survey extraction worker: only when the private Python service is configured (fail closed otherwise:
        // surveys stay Queued). Disable explicitly with CaptainIntegration:SurveyWorker:Enabled=false.
        if (builder.Configuration.GetValue<bool>("Services:Python:Enabled")
            && builder.Configuration.GetValue("CaptainIntegration:SurveyWorker:Enabled", true))
            services.AddHostedService<SurveyExtractionHostedService>();

        // Configurable report retention cleanup (explicitly opt-in; disabled by default).
        services.TryAddSingleton<ReportRetentionSweeper>();
        if (builder.Configuration.GetValue<bool>(ReportRetentionSweeper.EnabledKey))
            services.AddHostedService<ReportRetentionHostedService>();

        return true;
    }
}

/// <summary>Maps only the existing revision-history GET handlers of the M3 module.</summary>
public sealed class PlanRevisionHistoryEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);
        PlanEditorEndpointModule.MapRevisionHistoryEndpoints(apiV1);
    }
}

internal sealed class ReportRetentionHostedService(
    ReportRetentionSweeper sweeper,
    IConfiguration configuration,
    ILogger<ReportRetentionHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalMinutes = Math.Clamp(configuration.GetValue<int?>(ReportRetentionSweeper.SweepMinutesKey) ?? 60, 1, 1440);
        var retentionDays = Math.Clamp(configuration.GetValue<int?>(ReportRetentionSweeper.RetentionDaysKey) ?? 90, 1, 3650);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await sweeper.SweepOnceAsync(retentionDays, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Report retention sweep skipped due to {Type}", e.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken).ConfigureAwait(false);
        }
    }
}
