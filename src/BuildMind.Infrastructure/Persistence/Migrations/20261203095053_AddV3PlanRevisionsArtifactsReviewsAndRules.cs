using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddV3PlanRevisionsArtifactsReviewsAndRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "artifact_jobs_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    geometry_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    kinds = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    idempotency_key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "int", nullable: false),
                    cancel_requested = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    artifacts_done = table.Column<int>(type: "int", nullable: false),
                    failure_code = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    next_attempt_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    completed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_artifact_jobs_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_artifact_jobs_v3_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_artifact_jobs_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "generation_alternatives_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    job_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    alternative_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    strategy = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    footprint = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    ordinal = table.Column<int>(type: "int", nullable: false),
                    payload_json = table.Column<string>(type: "json", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_generation_alternatives_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_generation_alternatives_v3_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_generation_alternatives_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "generation_outcomes_v3",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    contract_version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    engine_version = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    reason_code = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    reason_category = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    customer_message = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    feasible_distinct_concepts = table.Column<int>(type: "int", nullable: false),
                    evidence_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    correlation_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    payload_json = table.Column<string>(type: "json", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_generation_outcomes_v3", x => x.job_id);
                    table.ForeignKey(
                        name: "fk_generation_outcomes_v3_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_generation_outcomes_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "plan_revisions_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    integrity_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    parent_integrity_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: true),
                    geometry_json = table.Column<string>(type: "longtext", nullable: false),
                    source = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    change_summary = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    regulation_context_json = table.Column<string>(type: "json", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan_revisions_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_plan_revisions_v3_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_plan_revisions_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "refinement_proposals_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    proposal_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    base_revision = table.Column<int>(type: "int", nullable: false),
                    base_integrity_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    kind = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false),
                    title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    request_text = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    interpreter = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    operations_json = table.Column<string>(type: "mediumtext", nullable: true),
                    result_integrity_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: true),
                    requirements_patch_json = table.Column<string>(type: "text", nullable: true),
                    state = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_refinement_proposals_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_refinement_proposals_v3_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refinement_proposals_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "regulation_rule_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    rule_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    version = table.Column<int>(type: "int", nullable: false),
                    category = table.Column<string>(type: "varchar(48)", maxLength: 48, nullable: false),
                    payload_json = table.Column<string>(type: "mediumtext", nullable: false),
                    payload_sha256 = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    synthetic = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    publication = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    reviewer_id = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false),
                    reviewed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    created_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulation_rule_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_regulation_rule_versions_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "requirements_revisions_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    payload_json = table.Column<string>(type: "mediumtext", nullable: false),
                    payload_sha256 = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    valid = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    conflicts_json = table.Column<string>(type: "mediumtext", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_requirements_revisions_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_requirements_revisions_v3_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_requirements_revisions_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "architect_reviews_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    architect_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    integrity_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    artifact_job_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    state = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false),
                    policy_version = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    entries_json = table.Column<string>(type: "json", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_architect_reviews_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_architect_reviews_v3_artifact_jobs_v3_job_id",
                        column: x => x.artifact_job_id,
                        principalTable: "artifact_jobs_v3",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_architect_reviews_v3_users_architect_id",
                        column: x => x.architect_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_architect_reviews_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "artifacts_v3",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    geometry_hash = table.Column<string>(type: "varchar(71)", maxLength: 71, nullable: false),
                    job_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    kind = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    file_name = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false),
                    media_type = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    drawings_version = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_artifacts_v3", x => x.id);
                    table.ForeignKey(
                        name: "fk_artifacts_v3_artifact_jobs_v3_job_id",
                        column: x => x.job_id,
                        principalTable: "artifact_jobs_v3",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_artifacts_v3_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "regulation_rule_publication_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    rule_version_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    action = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    actor = table.Column<Guid>(type: "char(36)", nullable: false),
                    at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulation_rule_publication_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_regulation_rule_publication_events_rule_versions",
                        column: x => x.rule_version_id,
                        principalTable: "regulation_rule_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_architect_reviews_v3_architect",
                table: "architect_reviews_v3",
                columns: new[] { "architect_id", "updated_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_architect_reviews_v3_artifact_job_id",
                table: "architect_reviews_v3",
                column: "artifact_job_id");

            migrationBuilder.CreateIndex(
                name: "ix_architect_reviews_v3_owner_project",
                table: "architect_reviews_v3",
                columns: new[] { "owner_id", "project_id" });

            migrationBuilder.CreateIndex(
                name: "ix_artifact_jobs_v3_due",
                table: "artifact_jobs_v3",
                columns: new[] { "state", "next_attempt_at_utc", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_artifact_jobs_v3_project_id",
                table: "artifact_jobs_v3",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_artifact_jobs_v3_owner_idempotency",
                table: "artifact_jobs_v3",
                columns: new[] { "owner_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_artifacts_v3_expires",
                table: "artifacts_v3",
                column: "expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_artifacts_v3_job_id",
                table: "artifacts_v3",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "ix_artifacts_v3_owner_job",
                table: "artifacts_v3",
                columns: new[] { "owner_id", "job_id" });

            migrationBuilder.CreateIndex(
                name: "ix_generation_alternatives_v3_owner_project_job",
                table: "generation_alternatives_v3",
                columns: new[] { "owner_id", "project_id", "job_id" });

            migrationBuilder.CreateIndex(
                name: "ix_generation_alternatives_v3_project_id",
                table: "generation_alternatives_v3",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_generation_alternatives_v3_job_alt",
                table: "generation_alternatives_v3",
                columns: new[] { "job_id", "alternative_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_generation_outcomes_v3_owner_project",
                table: "generation_outcomes_v3",
                columns: new[] { "owner_id", "project_id" });

            migrationBuilder.CreateIndex(
                name: "ix_generation_outcomes_v3_project_id",
                table: "generation_outcomes_v3",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_plan_revisions_v3_owner_project",
                table: "plan_revisions_v3",
                columns: new[] { "owner_id", "project_id" });

            migrationBuilder.CreateIndex(
                name: "ix_plan_revisions_v3_project_id",
                table: "plan_revisions_v3",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_plan_revisions_v3_integrity_hash",
                table: "plan_revisions_v3",
                column: "integrity_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_plan_revisions_v3_plan_revision",
                table: "plan_revisions_v3",
                columns: new[] { "plan_id", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_refinement_proposals_v3_project_id",
                table: "refinement_proposals_v3",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_refinement_proposals_v3_owner_plan_proposal",
                table: "refinement_proposals_v3",
                columns: new[] { "owner_id", "plan_id", "proposal_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_regulation_rule_publication_events_rule_version",
                table: "regulation_rule_publication_events",
                column: "rule_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_regulation_rule_versions_created_by",
                table: "regulation_rule_versions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_regulation_rule_versions_publication",
                table: "regulation_rule_versions",
                column: "publication");

            migrationBuilder.CreateIndex(
                name: "ux_regulation_rule_versions_rule_version",
                table: "regulation_rule_versions",
                columns: new[] { "rule_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_requirements_revisions_v3_owner_id",
                table: "requirements_revisions_v3",
                column: "owner_id");

            migrationBuilder.CreateIndex(
                name: "ux_requirements_revisions_v3_project_revision",
                table: "requirements_revisions_v3",
                columns: new[] { "project_id", "revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "architect_reviews_v3");

            migrationBuilder.DropTable(
                name: "artifacts_v3");

            migrationBuilder.DropTable(
                name: "generation_alternatives_v3");

            migrationBuilder.DropTable(
                name: "generation_outcomes_v3");

            migrationBuilder.DropTable(
                name: "plan_revisions_v3");

            migrationBuilder.DropTable(
                name: "refinement_proposals_v3");

            migrationBuilder.DropTable(
                name: "regulation_rule_publication_events");

            migrationBuilder.DropTable(
                name: "requirements_revisions_v3");

            migrationBuilder.DropTable(
                name: "artifact_jobs_v3");

            migrationBuilder.DropTable(
                name: "regulation_rule_versions");
        }
    }
}
