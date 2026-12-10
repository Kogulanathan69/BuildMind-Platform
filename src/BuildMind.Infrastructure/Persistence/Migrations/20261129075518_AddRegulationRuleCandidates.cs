using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRegulationRuleCandidates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "regulation_extraction_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    external_job_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    document_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    document_name = table.Column<string>(type: "varchar(260)", maxLength: 260, nullable: false),
                    synthetic = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    candidate_count = table.Column<int>(type: "int", nullable: false),
                    quarantined_count = table.Column<int>(type: "int", nullable: false),
                    conflict_count = table.Column<int>(type: "int", nullable: false),
                    duplicate_count = table.Column<int>(type: "int", nullable: false),
                    summary_json = table.Column<string>(type: "mediumtext", nullable: false),
                    requested_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulation_extraction_jobs", x => x.id);
                    table.ForeignKey(
                        name: "fk_regulation_extraction_jobs_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "regulation_rule_candidates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    job_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    rule_key = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    category = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    rule_type = table.Column<string>(type: "varchar(48)", maxLength: 48, nullable: false),
                    description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    comparator = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    normalized_value = table.Column<double>(type: "double", nullable: false),
                    normalized_unit = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    original_value = table.Column<double>(type: "double", nullable: false),
                    original_unit = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false),
                    jurisdiction_id = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    jurisdiction_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    zone = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    conditions_json = table.Column<string>(type: "text", nullable: false),
                    exceptions_json = table.Column<string>(type: "text", nullable: false),
                    conflict_ids_json = table.Column<string>(type: "text", nullable: false),
                    source_document_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    source_document_name = table.Column<string>(type: "varchar(260)", maxLength: 260, nullable: false),
                    source_pdf_page = table.Column<int>(type: "int", nullable: true),
                    source_clause = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    source_start_char = table.Column<int>(type: "int", nullable: true),
                    source_end_char = table.Column<int>(type: "int", nullable: true),
                    source_excerpt = table.Column<string>(type: "text", nullable: false),
                    extraction_method = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    review_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    legal_status_verified = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    active = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "char(36)", nullable: true),
                    reviewed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    review_reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    review_note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulation_rule_candidates", x => x.id);
                    table.ForeignKey(
                        name: "fk_regulation_rule_candidates_job",
                        column: x => x.job_id,
                        principalTable: "regulation_extraction_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_regulation_rule_candidates_users_reviewed_by",
                        column: x => x.reviewed_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_regulation_extraction_jobs_document_id",
                table: "regulation_extraction_jobs",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_regulation_extraction_jobs_requested_by",
                table: "regulation_extraction_jobs",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ux_regulation_extraction_jobs_external_id",
                table: "regulation_extraction_jobs",
                column: "external_job_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_regulation_rule_candidates_job_id",
                table: "regulation_rule_candidates",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "ix_regulation_rule_candidates_reviewed_by",
                table: "regulation_rule_candidates",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "ix_regulation_rule_candidates_status_jur",
                table: "regulation_rule_candidates",
                columns: new[] { "review_status", "jurisdiction_id" });

            migrationBuilder.CreateIndex(
                name: "ux_regulation_rule_candidates_job_rule",
                table: "regulation_rule_candidates",
                columns: new[] { "job_id", "rule_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "regulation_rule_candidates");

            migrationBuilder.DropTable(
                name: "regulation_extraction_jobs");
        }
    }
}
