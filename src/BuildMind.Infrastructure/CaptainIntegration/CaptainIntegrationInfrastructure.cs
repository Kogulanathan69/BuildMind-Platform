using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.Survey.Abstractions;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.Integration;
using BuildMind.Infrastructure.Persistence.Repositories.Planning;
using BuildMind.Infrastructure.Persistence.Repositories.Survey;
using BuildMind.Infrastructure.Survey;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// Infrastructure adapters for the Captain local-integration profile. The API composition root calls this only
/// after the Development-only guard has passed. Production composition never calls it.
/// </summary>
public static class CaptainIntegrationInfrastructure
{
    public static IServiceCollection AddCaptainIntegrationInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Shared fresh owner-scoped authorization read (Option A, C-01 A1/A2/A8).
        services.TryAddScoped<IProjectAuthorizationPort, ProjectOwnerAuthorizationPort>();

        // M3 revision history read side (existing MySQL adapter).
        services.TryAddScoped<IPlanRevisionHistoryQueryPort, MySqlPlanRevisionHistoryQuery>();
        services.TryAddScoped<IPlanRevisionHistoryService, PlanRevisionHistoryService>();

        // Requirements: every write uses the protected atomic path; the policy comes from an operator-supplied file.
        services.TryAddScoped<RequirementRevisionRepository>();
        services.TryAddScoped<IRequirementMutationStore, RequirementMutationStore>();
        services.Replace(ServiceDescriptor.Scoped<IRequirementRevisionRepository, OwnerProtectedRequirementRevisionRepository>());
        services.TryAddSingleton<ConfiguredRequirementCatalogueProvider>();
        services.TryAddScoped<RequirementCatalogueStore>();
        services.TryAddScoped<IRequirementCatalogueAdministration>(p => p.GetRequiredService<RequirementCatalogueStore>());
        services.TryAddScoped<IRequirementCatalogueProvider, PersistentRequirementCatalogueProvider>();
        services.AddScoped<IProposalApplier, CatalogueDraftProposalApplier>();

        // M2 survey upload/status: protected insert, CAS state updates, operator-provisioned private blob directory.
        services.TryAddScoped<IProjectOwnershipGate, ProjectOwnershipGate>();
        services.TryAddScoped<ISurveyRepository, SurveyRepository>();
        services.TryAddSingleton<ISurveyStorage>(provider =>
        {
            var directory = provider.GetRequiredService<IConfiguration>()[SurveyStorageDirectoryKey];
            return new DeferredDeleteSurveyStorage(new PrivateSurveyFileStorage(directory
                ?? throw new InvalidOperationException($"{SurveyStorageDirectoryKey} is required for survey upload.")),
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DeferredDeleteSurveyStorage>>());
        });

        // Captain planning: land revisions, generation jobs/candidates, plan creation, Python compute routes.
        services.TryAddScoped<ILandRevisionStore, MySqlLandRevisionStore>();
        services.TryAddScoped<IGenerationJobStore, MySqlGenerationJobStore>();
        services.TryAddScoped<IPlanCreationStore, MySqlPlanCreationStore>();
        services.TryAddTransient<IPlanningComputeClient, PlanningComputeClient>();
        services.TryAddTransient<BuildMind.Application.Features.Land.Abstractions.ILandGeometryValidator, BuildMind.Infrastructure.Integration.Land.PythonLandGeometryValidator>();
        services.TryAddSingleton<IGenerationPolicyProvider, FileGenerationPolicyProvider>();
        services.TryAddScoped<PublishedRegulatoryConstraintResolver>();
        services.TryAddScoped<IPlanningInputStampStore, V3.EfPlanningInputStampStore>();
        // Same envelope as generation for every later plan check; the V3 context provider is registered below.
        services.TryAddScoped<IApplicableRegulatoryConstraintResolver>(p => new V3.EnvelopeConstraintResolver(
            p.GetRequiredService<PublishedRegulatoryConstraintResolver>(),
            p.GetRequiredService<BuildMind.Application.Features.Generation.Contracts.IV3GenerationContextProvider>(),
            p.GetRequiredService<IPlanningComputeClient>()));

        // Phase 4: adapters for the existing M3 plan editor, revision and confirmation services.
        services.TryAddScoped<IPlanRevisionStore, MySqlPlanRevisionStore>();
        services.TryAddScoped<IApplicableInputRevisionSource, CaptainApplicableInputs>();
        services.TryAddScoped<IConfirmedLandRevisionPort, CaptainConfirmedLandPort>();
        services.TryAddScoped<IAuthorizedRequirementRevisionPort, CaptainAuthorizedRequirementPort>();
        services.TryAddScoped<EditGeometryHandoff>();
        services.TryAddScoped<BuildMind.Application.Features.Planning.IEditRejectionReasons>(p => p.GetRequiredService<EditGeometryHandoff>());
        services.TryAddScoped<IPlanEditorComputeClient, PlanEditorComputeClient>();
        services.TryAddScoped<ValidationLedgerWriter>();
        services.TryAddScoped<ICandidateValidationEvidenceSource, LedgerValidationEvidenceSource>();
        services.TryAddScoped<IPlanValidationEvidenceVerifier, LedgerValidationEvidenceVerifier>();
        services.TryAddScoped<MySqlCandidatePreviewStore>();
        services.TryAddScoped<ICandidatePreviewStore>(p => p.GetRequiredService<MySqlCandidatePreviewStore>());
        services.TryAddScoped<ICandidatePreviewTransaction>(p => p.GetRequiredService<MySqlCandidatePreviewStore>());
        services.TryAddSingleton<IValidationFreshnessPolicy, ConfiguredValidationFreshnessPolicy>();
        services.TryAddScoped<IFinalConfirmationTransaction, MySqlFinalConfirmationTransaction>();
        services.TryAddSingleton<IConfirmedPlanSnapshotSink, DurableConfirmationSink>();
        services.TryAddScoped<IPlanCatalog, MySqlPlanCatalog>();

        // Phase 6: reports (existing M5 generation/read candidates + PDF renderer) and architect workflow.
        services.TryAddSingleton<PrivateReportArtifactStore>();
        services.TryAddScoped<CaptainReportBoundary>();
        services.TryAddScoped<BuildMind.Application.Features.Reports.Services.IReportGenerationBoundaryCandidate>(p => p.GetRequiredService<CaptainReportBoundary>());
        services.TryAddScoped<BuildMind.Application.Features.Reports.Services.IReportReadBoundaryCandidate>(p => p.GetRequiredService<CaptainReportBoundary>());
        // M5 renderer (unchanged) + a Captain appendix of REAL regulation citations from the approved corpus (R-03).
        services.TryAddSingleton<BuildMind.Application.Features.Reports.Services.IPreliminaryReportRenderer>(p => new EvidenceCitingReportRenderer(
            new BuildMind.Infrastructure.Reports.PreliminaryPdfRenderer(), p.GetRequiredService<IServiceScopeFactory>(),
            p.GetRequiredService<Microsoft.Extensions.Logging.ILogger<EvidenceCitingReportRenderer>>()));
        services.TryAddScoped<BuildMind.Application.Features.ArchitectRequests.Services.IArchitectWorkflowBoundaryCandidate, CaptainArchitectBoundary>();

        // Survey extraction: integrity-checked blob reads, durable lease-based queue, Python extraction client, reader.
        services.TryAddSingleton<SurveyBlobReader>();
        services.TryAddScoped<SurveyWorkQueue>();
        services.TryAddScoped<SurveyExtractionProcessor>();
        services.TryAddScoped<ISurveyExtractionWork, SurveyExtractionWork>();
        services.TryAddScoped<SurveyStorageReconciler>();
        services.TryAddScoped<ISurveyReviewStore, MySqlSurveyReviewStore>();
        services.TryAddScoped<ISurveyFieldReviewStore, MySqlSurveyFieldReviewStore>();
        services.TryAddScoped<IProjectLocationPinStore, MySqlProjectLocationPinStore>();
        services.TryAddScoped<ISurveyBoundaryDraftStore, MySqlSurveyBoundaryDraftStore>();
        services.TryAddScoped<IProjectLifecycleReader, MySqlProjectLifecycleReader>();
        services.TryAddTransient<ISurveyExtractionClient, SurveyExtractionClient>();
        services.TryAddTransient<ILocationComparisonClient, LocationComparisonClient>();
        services.TryAddTransient<ISurveyPageRenderer, SurveyPageRenderer>();
        services.TryAddScoped<ISurveyExtractionReader, MySqlSurveyExtractionReader>();
        services.TryAddScoped<IPlanVersionAppendStore, MySqlPlanVersionAppendStore>();
        services.TryAddScoped<IReportCatalog, MySqlReportCatalog>();
        // AI edit proposals: unconfigured (503) unless the operator selects the local RULE-BASED parser (not an LLM).
        services.TryAddScoped<IAiEditProposalPort>(p =>
            p.GetRequiredService<IConfiguration>()["CaptainIntegration:AiEdit:Provider"] switch
            {
                "rule-based-local" => new RecordingAiEditProposalPort(new RuleBasedAiEditProposalPort(p.GetRequiredService<IPlanRevisionStore>()),
                    p.GetRequiredService<AiProposalRejectionContext>()),

                _ => new UnconfiguredAiEditProposalPort(),
            });
        services.TryAddScoped<AiProposalRejectionContext>();
        services.TryAddScoped(p => new LandEdgeRoleService(p.GetRequiredService<BuildMind.Infrastructure.Persistence.BuildMindDbContext>(),
            p.GetRequiredService<BuildMind.Infrastructure.Persistence.Transactions.TransactionRunner>(), p.GetService<TimeProvider>() ?? TimeProvider.System,
            p.GetService<BuildMind.Application.Abstractions.ICurrentUser>()));
        // V3 regulation-driven generation: approved rule store and context provider. Defaults keep V2 (rollback) and the
        // STEP 8B / G06 hold (BuildMind:V3:GenerationEngine = v2, RealRuleActivationAuthorised = false).
        services.TryAddSingleton(p =>
        {
            var cfg = p.GetRequiredService<IConfiguration>();
            return new V3.V3Options
            {
                GenerationEngine = cfg[V3.V3Options.Section + ":GenerationEngine"] ?? "v2",
                JurisdictionId = string.IsNullOrWhiteSpace(cfg[V3.V3Options.Section + ":JurisdictionId"]) ? null : cfg[V3.V3Options.Section + ":JurisdictionId"],
                RealRuleActivationAuthorised = bool.TryParse(cfg[V3.V3Options.Section + ":RealRuleActivationAuthorised"], out var real) && real,
            };
        });
        services.TryAddScoped(p => new V3.ApprovedRuleVersionStore(p.GetRequiredService<BuildMind.Infrastructure.Persistence.BuildMindDbContext>(),
            p.GetRequiredService<V3.V3Options>(), p.GetService<TimeProvider>() ?? TimeProvider.System));
        // V3 plans, edits, refinement proposals, requirements revisions and server-side artifacts (WP09-WP13).
        services.TryAddScoped<V3.V3RunCapture>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3PlanRevisionStore, V3.EfV3PlanRevisionStore>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3RefinementProposalStore, V3.EfRefinementProposalStore>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IArtifactJobStore, V3.EfArtifactJobStore>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IArtifactRecordStore, V3.EfArtifactRecordStore>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IRequirementsV3Store, V3.EfRequirementsV3Store>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3ProjectOwnership, V3.EfV3ProjectOwnership>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3ComputePort, V3.V3ComputeClient>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3GenerationResultSink, V3.V3GenerationResultSink>();
        services.TryAddSingleton(p =>
        {
            var cfg = p.GetRequiredService<IConfiguration>();
            var section = BuildMind.Application.Features.V3.ArtifactOptions.Section;
            return new BuildMind.Application.Features.V3.ArtifactOptions
            {
                MaxAttempts = int.TryParse(cfg[section + ":MaxAttempts"], out var a) ? a : 3,
                RetryDelaySeconds = int.TryParse(cfg[section + ":RetryDelaySeconds"], out var d) ? d : 30,
                MaxBytesPerOwner = long.TryParse(cfg[section + ":MaxBytesPerOwner"], out var o) ? o : 500L * 1024 * 1024,
                MaxBytesPerFile = long.TryParse(cfg[section + ":MaxBytesPerFile"], out var f) ? f : 25L * 1024 * 1024,
                RetentionDays = int.TryParse(cfg[section + ":RetentionDays"], out var r) ? r : 90,
            };
        });
        services.TryAddSingleton<BuildMind.Application.Features.V3.IArtifactBlobStore>(p =>
        {
            var root = p.GetRequiredService<IConfiguration>()[BuildMind.Application.Features.V3.ArtifactOptions.Section + ":StorageRoot"];
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException("BuildMind:V3:Artifacts:StorageRoot must be configured for server-side artifacts.");
            return new V3.FileSystemArtifactBlobStore(root);
        });
        services.TryAddScoped(p => new BuildMind.Application.Features.V3.V3PlanEditingService(
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3PlanRevisionStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ComputePort>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3RefinementProposalStore>(), p.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped(p => new BuildMind.Application.Features.V3.ArtifactJobService(
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3PlanRevisionStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IArtifactJobStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IArtifactRecordStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IArtifactBlobStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ComputePort>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.ArtifactOptions>(), p.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped(p => new BuildMind.Application.Features.V3.V3AiRefinementService(
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3PlanRevisionStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ComputePort>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3RefinementProposalStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.V3PlanEditingService>(), p.GetService<TimeProvider>() ?? TimeProvider.System,
            p.GetService<BuildMind.Application.Features.V3.IV3AiProposalProvider>()));
        // WP06 / WP07: customer-facing envelope and alternative comparison reads.
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3ProjectContextPort, V3.EfV3ProjectContextPort>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3EnvelopePort, V3.PythonV3EnvelopePort>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3GenerationReadPort, V3.EfV3GenerationReadPort>();
        services.TryAddScoped(p => new BuildMind.Application.Features.V3.V3CustomerViewService(
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ProjectContextPort>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3EnvelopePort>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3GenerationReadPort>(),
            p.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped(p => new V3.V3RuleChecker(p.GetRequiredService<BuildMind.Infrastructure.Integration.PythonServiceClient>()));
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3ArchitectReviewStore, V3.EfArchitectReviewStore>();
        services.TryAddScoped<BuildMind.Application.Features.V3.IV3ArchitectDirectory, V3.PrincipalArchitectDirectory>();
        services.TryAddScoped(p => new BuildMind.Application.Features.V3.V3ArchitectReviewService(
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ArchitectReviewStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3PlanRevisionStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IArtifactJobStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IArtifactRecordStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IArtifactBlobStore>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ArchitectDirectory>(), p.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped(p => new BuildMind.Application.Features.V3.RequirementsV3Service(
            p.GetRequiredService<BuildMind.Application.Features.V3.IRequirementsV3Store>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ProjectOwnership>(),
            p.GetRequiredService<BuildMind.Application.Features.V3.IV3ComputePort>(), p.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped<BuildMind.Application.Features.Generation.Contracts.IV3GenerationContextProvider>(p => new V3.V3GenerationContextProvider(
            p.GetRequiredService<BuildMind.Infrastructure.Persistence.BuildMindDbContext>(), p.GetRequiredService<V3.ApprovedRuleVersionStore>(),
            p.GetRequiredService<V3.V3Options>(), p.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped(p => new CaptainReadModels(p.GetRequiredService<BuildMind.Infrastructure.Persistence.BuildMindDbContext>(),
            p.GetService<TimeProvider>() ?? TimeProvider.System, new SurveyBlobReader(p.GetRequiredService<IConfiguration>())));

        // Administration: fresh principal reads, store with audit chain, proposal appliers, email.
        services.TryAddScoped<IPrincipalDirectory, MySqlPrincipalDirectory>();
        services.TryAddScoped<IAdministrationStore, MySqlAdministrationStore>();
        services.TryAddScoped<IAccountSecurityStore, MySqlAccountSecurityStore>();
        services.TryAddScoped<IArchitectPortalStore, MySqlArchitectPortalStore>();
        services.TryAddScoped<INotificationStore, MySqlNotificationStore>();
        services.TryAddScoped<IOutboxDispatcher, MySqlOutboxDispatcher>();
        services.AddScoped<IProposalApplier, SystemPolicyProposalApplier>();
        services.AddScoped<IProposalApplier, RegulatoryConstraintProposalApplier>();
        services.TryAddScoped<IRegulatoryConstraintAdministration, MySqlRegulatoryConstraintReader>();
        services.TryAddScoped<BuildMind.Application.Abstractions.Regulations.IRegulationRuleCandidateAdministration, RegulationRuleCandidateStore>();
        services.TryAddScoped<BuildMind.Application.Features.Projects.Services.IProjectLifecycleWriter, MySqlProjectLifecycleWriter>();
        services.TryAddScoped<BuildMind.Application.Features.Reports.Services.IEntitlementStore, MySqlEntitlementStore>();
        services.TryAddScoped(p =>
        {
            var cfg = p.GetRequiredService<IConfiguration>();
            var gate = bool.TryParse(cfg["CaptainIntegration:Entitlements:EnforceReportDownloadGate"], out var enabled) && enabled;
            var provider = cfg["CaptainIntegration:Entitlements:Provider"] ?? "none";
            return new BuildMind.Application.Features.Reports.Services.EntitlementOptions
            {
                EnforceReportDownloadGate = gate,
                Provider = provider,
            };
        });
        services.TryAddScoped<BuildMind.Application.Features.Reports.Services.EntitlementService>();
        services.Replace(ServiceDescriptor.Scoped<BuildMind.Application.Features.Projects.Services.IProjectIdempotencyStore, MySqlProjectIdempotencyStore>());
        services.TryAddSingleton<ISurveyMalwareScanner, SignatureSurveyMalwareScanner>();
        services.TryAddSingleton<SmtpEmailSender>();
        services.TryAddSingleton<ISystemEmailSender>(p => p.GetRequiredService<SmtpEmailSender>());
        services.TryAddScoped<BuildMind.Application.Features.Auth.Abstractions.IPasswordResetTokenProvider,
            BuildMind.Infrastructure.Identity.PasswordResetTokenProvider>();

        return services;
    }

    /// <summary>Routes password-recovery email through the configured SMTP sender (Development, loopback by default).</summary>
    public static IServiceCollection UseCaptainSmtpForPasswordRecovery(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<BuildMind.Application.Features.Auth.Abstractions.IPasswordResetEmailSender>(
            p => p.GetRequiredService<SmtpEmailSender>()));
        return services;
    }

    /// <summary>Absolute path of an operator-provisioned, exclusive private directory for survey files.</summary>
    public const string SurveyStorageDirectoryKey = "CaptainIntegration:SurveyStorageDirectory";
}
