using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSurveyBoundaryDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "survey_boundary_drafts",
                columns: table => new
                {
                    survey_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    extraction_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<string>(type: "varchar(12)", maxLength: 12, nullable: false),
                    draft_json = table.Column<string>(type: "text", nullable: false),
                    updated_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_survey_boundary_drafts", x => x.survey_id);
                    table.ForeignKey(
                        name: "fk_survey_boundary_drafts_extractions",
                        column: x => x.extraction_id,
                        principalTable: "survey_extractions",
                        principalColumn: "extraction_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_survey_boundary_drafts_projects",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_survey_boundary_drafts_surveys",
                        column: x => x.survey_id,
                        principalTable: "surveys",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_survey_boundary_drafts_users",
                        column: x => x.updated_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_survey_boundary_drafts_extraction_id",
                table: "survey_boundary_drafts",
                column: "extraction_id");

            migrationBuilder.CreateIndex(
                name: "ix_survey_boundary_drafts_project_id",
                table: "survey_boundary_drafts",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_survey_boundary_drafts_updated_by",
                table: "survey_boundary_drafts",
                column: "updated_by");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "survey_boundary_drafts");
        }
    }
}
