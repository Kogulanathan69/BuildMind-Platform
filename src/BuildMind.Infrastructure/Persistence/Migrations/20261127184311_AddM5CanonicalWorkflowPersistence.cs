using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddM5CanonicalWorkflowPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "preliminary_reports",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    report_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    confirmation_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    status = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    content_sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    content_length = table.Column<long>(type: "bigint", nullable: true),
                    published_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_preliminary_reports", x => new { x.project_id, x.report_id });
                    table.CheckConstraint("ck_preliminary_reports_state", "(status = 'Pending' AND content_sha256 IS NULL AND content_length IS NULL AND published_at_utc IS NULL) OR (status = 'Published' AND content_sha256 IS NOT NULL AND CHAR_LENGTH(content_sha256) = 64 AND content_length > 0 AND content_length IS NOT NULL AND published_at_utc IS NOT NULL AND published_at_utc >= created_at_utc) OR (status = 'Failed' AND content_sha256 IS NULL AND content_length IS NULL AND published_at_utc IS NULL)");
                    table.ForeignKey(
                        name: "fk_preliminary_reports_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_preliminary_reports_project_id_plan_id_confirmation_id",
                        columns: x => new { x.project_id, x.plan_id, x.confirmation_id },
                        principalTable: "final_plan_confirmations",
                        principalColumns: new[] { "project_id", "plan_id", "confirmation_id" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "requirement_confirmations",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    confirmation_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision_number = table.Column<long>(type: "bigint", nullable: false),
                    snapshot_sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    confirmed_actor_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    confirmed_auth_version = table.Column<long>(type: "bigint", nullable: false),
                    confirmed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    revoked_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    revoked_actor_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    revoke_operation_id = table.Column<Guid>(type: "char(36)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_requirement_confirmations", x => new { x.project_id, x.revision_id });
                    table.CheckConstraint("ck_requirement_confirmations_state", "revision_number > 0 AND confirmed_auth_version > 0 AND CHAR_LENGTH(snapshot_sha256) = 64 AND ((revoked_at_utc IS NULL AND revoked_actor_id IS NULL AND revoke_operation_id IS NULL) OR (revoked_at_utc >= confirmed_at_utc AND revoked_actor_id IS NOT NULL AND revoke_operation_id IS NOT NULL AND revoked_at_utc IS NOT NULL))");
                    table.ForeignKey(
                        name: "fk_requirement_confirmations_confirmed_actor_id",
                        column: x => x.confirmed_actor_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_requirement_confirmations_project_id_revision_id",
                        columns: x => new { x.project_id, x.revision_id },
                        principalTable: "requirement_revisions",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_requirement_confirmations_revoked_actor_id",
                        column: x => x.revoked_actor_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "architect_requests",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    request_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    report_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    requested_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    recipient_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_architect_requests", x => new { x.project_id, x.request_id });
                    table.ForeignKey(
                        name: "fk_architect_requests_project_id_report_id",
                        columns: x => new { x.project_id, x.report_id },
                        principalTable: "preliminary_reports",
                        principalColumns: new[] { "project_id", "report_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_architect_requests_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "share_consents",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    consent_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    request_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    granted_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    policy_version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    documents_json = table.Column<string>(type: "json", nullable: false),
                    granted_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    withdrawn_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    withdrawn_by = table.Column<Guid>(type: "char(36)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_share_consents", x => new { x.project_id, x.consent_id });
                    table.CheckConstraint("ck_share_consents_state", "(withdrawn_at_utc IS NULL AND withdrawn_by IS NULL) OR (withdrawn_at_utc IS NOT NULL AND withdrawn_by IS NOT NULL AND withdrawn_at_utc >= granted_at_utc)");
                    table.ForeignKey(
                        name: "fk_share_consents_granted_by",
                        column: x => x.granted_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_share_consents_project_id_request_id",
                        columns: x => new { x.project_id, x.request_id },
                        principalTable: "architect_requests",
                        principalColumns: new[] { "project_id", "request_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_share_consents_withdrawn_by",
                        column: x => x.withdrawn_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_architect_requests_project_id_report_id",
                table: "architect_requests",
                columns: new[] { "project_id", "report_id" });

            migrationBuilder.CreateIndex(
                name: "ix_architect_requests_requested_by",
                table: "architect_requests",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_preliminary_reports_created_by",
                table: "preliminary_reports",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_preliminary_reports_project_id_plan_id_confirmation_id",
                table: "preliminary_reports",
                columns: new[] { "project_id", "plan_id", "confirmation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_requirement_confirmations_confirmed_actor_id",
                table: "requirement_confirmations",
                column: "confirmed_actor_id");

            migrationBuilder.CreateIndex(
                name: "ix_requirement_confirmations_project_id_revision_id",
                table: "requirement_confirmations",
                columns: new[] { "project_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_requirement_confirmations_revoked_actor_id",
                table: "requirement_confirmations",
                column: "revoked_actor_id");

            migrationBuilder.CreateIndex(
                name: "ux_requirement_confirmations_confirmation_id",
                table: "requirement_confirmations",
                column: "confirmation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_requirement_confirmations_revoke_operation_id",
                table: "requirement_confirmations",
                column: "revoke_operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_share_consents_granted_by",
                table: "share_consents",
                column: "granted_by");

            migrationBuilder.CreateIndex(
                name: "ix_share_consents_project_id_request_id",
                table: "share_consents",
                columns: new[] { "project_id", "request_id" });

            migrationBuilder.CreateIndex(
                name: "ix_share_consents_withdrawn_by",
                table: "share_consents",
                column: "withdrawn_by");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "requirement_confirmations");

            migrationBuilder.DropTable(
                name: "share_consents");

            migrationBuilder.DropTable(
                name: "architect_requests");

            migrationBuilder.DropTable(
                name: "preliminary_reports");
        }
    }
}
