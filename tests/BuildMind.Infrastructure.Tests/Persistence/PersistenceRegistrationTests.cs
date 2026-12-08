using System.Data;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Infrastructure.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.Persistence;

/// <summary>
/// Persistence registration in the real API host (BE-M4-D02a). No test here opens a database connection:
/// synthetic connection strings point at port 1 and connections are only inspected, never opened.
/// </summary>
public sealed class PersistenceRegistrationTests
{
    private const string Secret = DatabaseOptionsTests.Secret;

    /// <summary>The reviewed initial migration committed in STEP 06-E3 (generated in CI run 44314331460).</summary>
    internal const string InitialMigrationId = "20261118133137_InitialFeatureSchema";
    internal const string AuthorizationMigrationId =
    "20261119092022_AddProjectAuthorizationVersion";
    /// <summary>STEP 05 Batch 2A session-security schema (pending M4 migration approval).</summary>
    internal const string SessionSecurityMigrationId = "20261120202215_AddSessionSecurity";
    internal const string PlanRevisionHistoryMigrationId = "20261122080431_AddPlanRevisionHistory";
    internal const string AtomicPlanMutationMigrationId = "20261125053527_AddAtomicPlanMutationPersistence";
    internal const string LandRevisionMigrationId = "20261127114628_AddLandRevisionPersistence";
    internal static readonly string[] M4Tables =
        ["atomic_plan_mutation_receipts", "final_plan_confirmations", "password_reset_tokens", "plan_edit_candidates", "plan_revisions", "plans", "project_requirement_heads", "projects", "refresh_tokens", "requirement_revisions", "users"];

    /// <summary>
    /// Captain full-backend completion: additive feature migrations after the M4 baseline, with their tables and
    /// foreign keys. Mirrors <c>BuildMindMigrationTests.CaptainMigrations</c> in the live MySQL suite.
    /// </summary>
    internal static readonly (string Migration, string[] Tables, string[] ForeignKeys)[] CaptainMigrations =
    [
        ("20261124095515_AddSurveys", ["surveys"], ["fk_surveys_projects_project_id", "fk_surveys_users_uploaded_by"]),
        ("20261124104612_AddCaptainPlanningWorkflow",
            ["generation_candidates", "generation_jobs", "land_revisions", "plan_validation_evidence"],
            ["fk_generation_candidates_generation_jobs", "fk_generation_candidates_projects_project_id",
             "fk_generation_jobs_land_revisions", "fk_generation_jobs_projects_project_id", "fk_generation_jobs_users_requested_by",
             "fk_land_revisions_projects_project_id", "fk_land_revisions_users_created_by",
             "fk_plan_validation_evidence_projects_project_id"]),
        ("20261124112814_AddCaptainPlanLifecycle", ["captain_plan_edit_candidates", "plan_confirmations"],
            ["fk_plan_confirmations_plan_revisions", "fk_plan_confirmations_users_confirmed_by",
             "fk_captain_plan_edit_candidates_plan_validation_evidence", "fk_captain_plan_edit_candidates_plans", "fk_captain_plan_edit_candidates_users_owner_id"]),
        ("20261124114516_AddGenerationEvidencePackId", [], []),
        ("20261124120204_AddCaptainDeliverables", ["architect_requests", "reports"],
            ["fk_architect_requests_projects_project_id", "fk_architect_requests_reports", "fk_architect_requests_users_granted_by",
             "fk_reports_plan_confirmations", "fk_reports_projects_project_id", "fk_reports_users_requested_by"]),
        ("20261124170241_AddSurveyExtraction", ["survey_extractions"],
            ["fk_survey_extractions_projects_project_id", "fk_survey_extractions_surveys"]),
        ("20261124182132_AddAdministration", ["admin_audit_chain_head", "admin_audit_events", "principal_roles", "staff_change_proposals", "staff_profiles", "staff_task_notes", "staff_tasks", "system_policies"],
            ["fk_admin_audit_events_users_actor_id", "fk_principal_roles_users_granted_by", "fk_principal_roles_users_revoked_by", "fk_principal_roles_users_user_id", "fk_staff_change_proposals_users_proposed_by", "fk_staff_change_proposals_users_reviewed_by", "fk_staff_profiles_users_created_by", "fk_staff_profiles_users_user_id", "fk_staff_task_notes_staff_tasks_task_id", "fk_staff_task_notes_users_author_id", "fk_staff_tasks_projects_project_id", "fk_staff_tasks_users_assigned_to", "fk_staff_tasks_users_created_by", "fk_system_policies_users_updated_by"]),
        ("20261124184000_AddAccountSecurity", ["account_security", "security_events"],
            ["fk_account_security_users_user_id", "fk_security_events_users_user_id"]),
        ("20261124185244_AddSurveyExtractionReviews", ["survey_extraction_reviews"],
            ["fk_survey_extraction_reviews_extractions", "fk_survey_extraction_reviews_projects", "fk_survey_extraction_reviews_users"]),
        ("20261124190404_AddCatalogueAndArchitectPortal", ["architect_feedback", "architect_profiles", "architect_request_responses", "notification_preferences", "notifications", "outbox_messages", "requirement_catalogue_versions"],
            ["fk_architect_feedback_requests", "fk_architect_feedback_users", "fk_architect_profiles_users_user_id", "fk_architect_profiles_users_verified_by", "fk_architect_request_responses_requests", "fk_architect_request_responses_users", "fk_notification_preferences_users", "fk_notifications_users_user_id", "fk_outbox_messages_users_recipient", "fk_requirement_catalogue_versions_created_by", "fk_requirement_catalogue_versions_published_by"]),
        ("20261125030045_AddLandCoordinateFrame", [], []),
        ("20261125103924_AddLandEdgeRoles", ["land_edge_roles"],
            ["fk_land_edge_roles_land_revisions", "fk_land_edge_roles_projects_project_id", "fk_land_edge_roles_users_reviewed_by"]),
        ("20261126173737_AddRequirementMutationReceipts", ["requirement_mutation_receipts"],
            ["fk_requirement_mutation_receipts_revision"]),
        ("20261127153155_AddLandMetadataAndConstraints", [], []),
        ("20261128180803_AddRegulatoryConstraintsAndProjectIdempotency", ["project_idempotency_keys", "regulatory_constraint_sets"],
            ["fk_project_idempotency_keys_projects_project_id", "fk_project_idempotency_keys_users_owner_id", "fk_regulatory_constraint_sets_users_approved_by"]),
        ("20261129075518_AddRegulationRuleCandidates", ["regulation_extraction_jobs", "regulation_rule_candidates"],
            ["fk_regulation_extraction_jobs_users_requested_by", "fk_regulation_rule_candidates_job", "fk_regulation_rule_candidates_users_reviewed_by"]),
        ("20261129094444_AddM5ReconciledRequirementConfirmation", ["requirement_confirmations"], ["fk_requirement_confirmations_confirmed_actor_id", "fk_requirement_confirmations_project_id_revision_id", "fk_requirement_confirmations_revoked_actor_id"]),
        ("20261129152242_AddEmailOtpVerification", ["email_otp_challenges"], ["fk_email_otp_users_user_id"]),
        ("20261129181904_AddDurableJobsMustChangePasswordAndEntitlements", ["subscription_entitlements"], ["fk_subscription_entitlements_users_user_id"]),
        ("20261203095053_AddV3PlanRevisionsArtifactsReviewsAndRules",
            ["architect_reviews_v3", "artifact_jobs_v3", "artifacts_v3", "generation_alternatives_v3", "generation_outcomes_v3", "plan_revisions_v3", "refinement_proposals_v3", "requirements_revisions_v3", "regulation_rule_publication_events", "regulation_rule_versions"],
            ["fk_architect_reviews_v3_artifact_jobs_v3_job_id", "fk_architect_reviews_v3_users_architect_id", "fk_architect_reviews_v3_users_owner_id", "fk_artifact_jobs_v3_projects_project_id", "fk_artifact_jobs_v3_users_owner_id", "fk_artifacts_v3_artifact_jobs_v3_job_id", "fk_artifacts_v3_users_owner_id", "fk_generation_alternatives_v3_projects_project_id", "fk_generation_alternatives_v3_users_owner_id", "fk_generation_outcomes_v3_projects_project_id", "fk_generation_outcomes_v3_users_owner_id", "fk_plan_revisions_v3_projects_project_id", "fk_plan_revisions_v3_users_owner_id", "fk_refinement_proposals_v3_projects_project_id", "fk_refinement_proposals_v3_users_owner_id", "fk_requirements_revisions_v3_projects_project_id", "fk_requirements_revisions_v3_users_owner_id", "fk_regulation_rule_publication_events_rule_versions", "fk_regulation_rule_versions_users_created_by"]),
        ("20261206021221_AddSurveyIntelligenceLocationAndFieldReviews", ["project_location_pins", "survey_field_reviews"],
            ["fk_project_location_pins_projects", "fk_project_location_pins_users", "fk_survey_field_reviews_extractions", "fk_survey_field_reviews_projects", "fk_survey_field_reviews_users"]),
        ("20261206053633_AddSurveyBoundaryDrafts", ["survey_boundary_drafts"],
            ["fk_survey_boundary_drafts_extractions", "fk_survey_boundary_drafts_projects", "fk_survey_boundary_drafts_surveys", "fk_survey_boundary_drafts_users"]),
        // Adds the nullable land_revisions.measurement_basis column only: no new tables or foreign keys.
        ("20261207090000_AddLandMeasurementBasis", [], []),
    ];

    internal static readonly string[] ApprovedTables =
        [.. M4Tables.Concat(CaptainMigrations.SelectMany(m => m.Tables)).Order(StringComparer.Ordinal)];

    internal static readonly string[] AllMigrationIds =
        new[] { InitialMigrationId, AuthorizationMigrationId, SessionSecurityMigrationId, PlanRevisionHistoryMigrationId, AtomicPlanMutationMigrationId, LandRevisionMigrationId }
            .Concat(CaptainMigrations.Select(m => m.Migration))
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public async Task Shipped_configuration_starts_with_the_database_disabled()
    {
        await using var factory = new BuildMindApiFactory("Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Disabled_database_refuses_to_build_a_context()
    {
        await using var factory = new BuildMindApiFactory("Production");
        using var scope = factory.Services.CreateScope();

        var exception = Record.Exception(() => scope.ServiceProvider.GetRequiredService<BuildMindDbContext>());

        var invalid = Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(PersistenceServiceCollectionExtensions.DisabledMessage, invalid.Message);
    }

    [Fact]
    public async Task Disabled_database_ignores_an_unparseable_connection_string()
    {
        await using var factory = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?> { ["ConnectionStrings:BuildMind"] = "not a connection string" });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Enabled_database_without_connection_string_fails_at_startup()
    {
        await using var factory = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?> { ["Database:Enabled"] = "true" });

        var exception = Record.Exception(() => factory.CreateClient());

        var validation = ExceptionChains.RequireStartupOptionsValidationFailure(exception, factory.Logs);
        Assert.Contains(validation.Failures, f => f.StartsWith("ConnectionStrings:BuildMind is required", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Root_connection_fails_at_startup_without_leaking_the_password()
    {
        await using var factory = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?>
            {
                ["Database:Enabled"] = "true",
                ["ConnectionStrings:BuildMind"] = "Server=127.0.0.1;Port=1;Database=buildmind_synthetic;User ID=root;Password=" + Secret,
            });

        var exception = Record.Exception(() => factory.CreateClient());

        var validation = ExceptionChains.RequireStartupOptionsValidationFailure(exception, factory.Logs);
        Assert.Contains(validation.Failures, f => f.Contains("must not use the root account", StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, validation.Message, StringComparison.Ordinal);
        Assert.NotEmpty(factory.Logs.Entries);
        Assert.All(factory.Logs.Entries, e => Assert.DoesNotContain(Secret, e.AllText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_rejects_unverified_tls_at_startup()
    {
        await using var factory = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?>
            {
                ["Database:Enabled"] = "true",
                ["ConnectionStrings:BuildMind"] = "Server=127.0.0.1;Port=1;Database=buildmind_synthetic;User ID=bm_synthetic;SslMode=Required;Password=" + Secret,
            });

        var exception = Record.Exception(() => factory.CreateClient());

        var validation = ExceptionChains.RequireStartupOptionsValidationFailure(exception, factory.Logs);
        Assert.Contains(validation.Failures, f => f.Contains("VerifyFull", StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, validation.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Development_accepts_encrypted_loopback_connection_without_identity_verification()
    {
        await using var factory = new BuildMindApiFactory(
            "Development",
            new Dictionary<string, string?>
            {
                ["Database:Enabled"] = "true",
                ["ConnectionStrings:BuildMind"] = "Server=127.0.0.1;Port=1;Database=buildmind_synthetic;User ID=bm_synthetic;SslMode=Required;Password=" + Secret,
            });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Enabled_database_builds_a_mysql_context_without_connecting_or_migrating()
    {
        await using var factory = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?>
            {
                ["Database:Enabled"] = "true",
                ["Database:CommandTimeoutSeconds"] = "45",
                ["ConnectionStrings:BuildMind"] = DatabaseOptionsTests.ValidConnection,
            });
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();

        var context = scope.ServiceProvider.GetRequiredService<BuildMindDbContext>();

        Assert.StartsWith("MySql", context.Database.ProviderName, StringComparison.Ordinal);
        Assert.Equal(45, context.Database.GetCommandTimeout());
        Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
        // D03: exactly the approved persistence records (was "no entity types" in D02a).
        Assert.Equal(
            ApprovedTables,
            context.Model.GetEntityTypes().Select(e => e.GetTableName()).OrderBy(t => t, StringComparer.Ordinal));
        // The committed, reviewed migration is discoverable but never applied at start-up: the connection above
        // is still closed after the host started, so nothing connected to (let alone migrated) the database.
        Assert.Equal(AllMigrationIds, context.Database.GetMigrations());
        Assert.All(factory.Logs.Entries, e => Assert.DoesNotContain(Secret, e.AllText, StringComparison.Ordinal));
    }

    [Fact]
    public void Failure_events_that_quote_provider_messages_are_not_logged()
    {
        using var context = BuildMind.Infrastructure.Persistence.DesignTime.BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);
        var core = context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!;

        Assert.All(MySqlContextOptions.SuppressedFailureEvents, eventId =>
            Assert.Equal(WarningBehavior.Ignore, core.WarningsConfiguration.GetBehavior(eventId)));
        Assert.False(core.IsSensitiveDataLoggingEnabled);
    }

    [Fact]
    public async Task Requirement_revision_repository_is_registered_scoped_and_needs_an_enabled_database()
    {
        await using var enabled = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?>
            {
                ["Database:Enabled"] = "true",
                ["ConnectionStrings:BuildMind"] = DatabaseOptionsTests.ValidConnection,
            });
        _ = enabled.Services;
        using var first = enabled.Services.CreateScope();
        using var second = enabled.Services.CreateScope();

        var repository = first.ServiceProvider
            .GetRequiredService<BuildMind.Application.Features.Requirements.Abstractions.IRequirementRevisionRepository>();
        Assert.IsType<BuildMind.Infrastructure.Persistence.Repositories.Requirements.RequirementRevisionRepository>(repository);
        Assert.NotSame(repository, second.ServiceProvider
            .GetRequiredService<BuildMind.Application.Features.Requirements.Abstractions.IRequirementRevisionRepository>());

        await using var disabled = new BuildMindApiFactory("Production");
        using var scope = disabled.Services.CreateScope();
        var refused = Record.Exception(() => scope.ServiceProvider
            .GetRequiredService<BuildMind.Application.Features.Requirements.Abstractions.IRequirementRevisionRepository>());
        Assert.Equal(PersistenceServiceCollectionExtensions.DisabledMessage, Assert.IsType<InvalidOperationException>(refused).Message);
    }

    [Fact]
    public async Task Context_and_transaction_helper_are_scoped()
    {
        await using var factory = new BuildMindApiFactory(
            "Production",
            new Dictionary<string, string?>
            {
                ["Database:Enabled"] = "true",
                ["ConnectionStrings:BuildMind"] = DatabaseOptionsTests.ValidConnection,
            });
        _ = factory.Services;

        using var first = factory.Services.CreateScope();
        using var second = factory.Services.CreateScope();

        Assert.Same(
            first.ServiceProvider.GetRequiredService<BuildMindDbContext>(),
            first.ServiceProvider.GetRequiredService<BuildMindDbContext>());
        Assert.NotSame(
            first.ServiceProvider.GetRequiredService<BuildMindDbContext>(),
            second.ServiceProvider.GetRequiredService<BuildMindDbContext>());
        Assert.NotSame(
            first.ServiceProvider.GetRequiredService<TransactionRunner>(),
            second.ServiceProvider.GetRequiredService<TransactionRunner>());
    }
}
