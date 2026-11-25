using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAtomicPlanMutationPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_plan_revisions_geometry_size",
                table: "plan_revisions");

            migrationBuilder.AddColumn<string>(
                name: "validation_issue_codes_json",
                table: "plan_revisions",
                type: "mediumtext",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "atomic_plan_mutation_receipts",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    operation_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    operation = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    fingerprint_profile_version = table.Column<int>(type: "int", nullable: false),
                    fingerprint = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    authenticated_actor_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    authorization_version = table.Column<long>(type: "bigint", nullable: false),
                    durable_outcome_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    outcome_payload_version = table.Column<int>(type: "int", nullable: false),
                    outcome_payload_json = table.Column<string>(type: "longtext", nullable: false),
                    recorded_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_atomic_plan_mutation_receipts", x => new { x.project_id, x.plan_id, x.operation_id });
                    table.CheckConstraint("ck_atomic_receipts_auth_version", "authorization_version > 0");
                    table.CheckConstraint("ck_atomic_receipts_fingerprint_size", "OCTET_LENGTH(fingerprint) = 32");
                    table.CheckConstraint("ck_atomic_receipts_fingerprint_version", "fingerprint_profile_version > 0");
                    table.CheckConstraint("ck_atomic_receipts_operation", "BINARY operation IN ('CandidateCreate', 'CandidateApply', 'CandidateReject', 'CandidateExpire', 'PlanRevisionAppend', 'FinalPlanConfirmation')");
                    table.CheckConstraint("ck_atomic_receipts_payload_json", "JSON_VALID(outcome_payload_json) = 1");
                    table.CheckConstraint("ck_atomic_receipts_payload_version", "outcome_payload_version > 0");
                    table.ForeignKey(
                        name: "fk_atomic_receipts_plans",
                        columns: x => new { x.project_id, x.plan_id },
                        principalTable: "plans",
                        principalColumns: new[] { "project_id", "plan_id" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "final_plan_confirmations",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    confirmation_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    exact_revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    land_revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    requirements_revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    geometry_hash = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    validation_evidence_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    confirmed_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    warning_acknowledged = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    confirmed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_final_plan_confirmations", x => new { x.project_id, x.plan_id, x.confirmation_id });
                    table.CheckConstraint("ck_final_confirmations_geometry_hash", "OCTET_LENGTH(geometry_hash) = 32");
                    table.ForeignKey(
                        name: "fk_final_confirmations_plans",
                        columns: x => new { x.project_id, x.plan_id },
                        principalTable: "plans",
                        principalColumns: new[] { "project_id", "plan_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_final_confirmations_revision",
                        columns: x => new { x.project_id, x.plan_id, x.exact_revision_id },
                        principalTable: "plan_revisions",
                        principalColumns: new[] { "project_id", "plan_id", "revision_id" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "plan_edit_candidates",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    candidate_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    base_revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    land_revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    requirements_revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    command_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    geometry_json = table.Column<string>(type: "mediumtext", nullable: false),
                    geometry_hash = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    geometry_schema_version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    validation_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    validator_version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    validation_geometry_hash = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    geometry_valid = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    requirements_match = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    regulatory_evidence_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    has_blocking_issues = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    validation_issue_codes_json = table.Column<string>(type: "mediumtext", nullable: false),
                    validated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    applied_revision_id = table.Column<Guid>(type: "char(36)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan_edit_candidates", x => new { x.project_id, x.plan_id, x.candidate_id });
                    table.CheckConstraint("ck_plan_candidates_applied_revision", "(status = 'Applied' AND applied_revision_id IS NOT NULL) OR (status <> 'Applied' AND applied_revision_id IS NULL)");
                    table.CheckConstraint("ck_plan_candidates_digest_sizes", "OCTET_LENGTH(geometry_hash) = 32 AND OCTET_LENGTH(validation_geometry_hash) = 32");
                    table.CheckConstraint("ck_plan_candidates_expiry", "expires_at_utc > created_at_utc");
                    table.CheckConstraint("ck_plan_candidates_geometry_size", "OCTET_LENGTH(geometry_json) BETWEEN 1 AND 4194304");
                    table.CheckConstraint("ck_plan_candidates_issue_codes_json", "JSON_VALID(validation_issue_codes_json) = 1");
                    table.CheckConstraint("ck_plan_candidates_status", "BINARY status IN ('Pending', 'Applied', 'Rejected', 'Expired')");
                    table.CheckConstraint("ck_plan_candidates_validation_binding", "geometry_hash = validation_geometry_hash");
                    table.CheckConstraint("ck_plan_candidates_validation_safe", "geometry_valid = 1 AND has_blocking_issues = 0");
                    table.ForeignKey(
                        name: "fk_plan_candidates_applied_revision",
                        columns: x => new { x.project_id, x.plan_id, x.applied_revision_id },
                        principalTable: "plan_revisions",
                        principalColumns: new[] { "project_id", "plan_id", "revision_id" });
                    table.ForeignKey(
                        name: "fk_plan_candidates_base_revision",
                        columns: x => new { x.project_id, x.plan_id, x.base_revision_id },
                        principalTable: "plan_revisions",
                        principalColumns: new[] { "project_id", "plan_id", "revision_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_plan_candidates_plans",
                        columns: x => new { x.project_id, x.plan_id },
                        principalTable: "plans",
                        principalColumns: new[] { "project_id", "plan_id" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.AddCheckConstraint(
                name: "ck_plan_revisions_geometry_size",
                table: "plan_revisions",
                sql: "OCTET_LENGTH(geometry_json) BETWEEN 1 AND 4194304");

            migrationBuilder.CreateIndex(
                name: "ix_atomic_receipts_outcome",
                table: "atomic_plan_mutation_receipts",
                columns: new[] { "project_id", "plan_id", "durable_outcome_id" });

            migrationBuilder.CreateIndex(
                name: "ix_final_confirmations_time",
                table: "final_plan_confirmations",
                columns: new[] { "project_id", "plan_id", "confirmed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_final_plan_confirmations_project_id_plan_id_exact_revision_id",
                table: "final_plan_confirmations",
                columns: new[] { "project_id", "plan_id", "exact_revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_plan_candidates_status_expiry",
                table: "plan_edit_candidates",
                columns: new[] { "project_id", "plan_id", "status", "expires_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_plan_edit_candidates_project_id_plan_id_applied_revision_id",
                table: "plan_edit_candidates",
                columns: new[] { "project_id", "plan_id", "applied_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_plan_edit_candidates_project_id_plan_id_base_revision_id",
                table: "plan_edit_candidates",
                columns: new[] { "project_id", "plan_id", "base_revision_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "atomic_plan_mutation_receipts");

            migrationBuilder.DropTable(
                name: "final_plan_confirmations");

            migrationBuilder.DropTable(
                name: "plan_edit_candidates");

            migrationBuilder.DropCheckConstraint(
                name: "ck_plan_revisions_geometry_size",
                table: "plan_revisions");

            migrationBuilder.DropColumn(
                name: "validation_issue_codes_json",
                table: "plan_revisions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_plan_revisions_geometry_size",
                table: "plan_revisions",
                sql: "OCTET_LENGTH(geometry_json) BETWEEN 1 AND 262144");
        }
    }
}
