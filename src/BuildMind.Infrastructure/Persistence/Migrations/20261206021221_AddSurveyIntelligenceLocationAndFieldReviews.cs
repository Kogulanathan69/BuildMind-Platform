using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSurveyIntelligenceLocationAndFieldReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_location_pins",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    latitude = table.Column<double>(type: "double", nullable: false),
                    longitude = table.Column<double>(type: "double", nullable: false),
                    locality_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    version = table.Column<int>(type: "int", nullable: false),
                    updated_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_location_pins", x => x.project_id);
                    table.ForeignKey(
                        name: "fk_project_location_pins_projects",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_project_location_pins_users",
                        column: x => x.updated_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "survey_field_reviews",
                columns: table => new
                {
                    review_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    extraction_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    survey_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    version = table.Column<int>(type: "int", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    fields_json = table.Column<string>(type: "mediumtext", nullable: false),
                    location_outcome = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: true),
                    location_explanation = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    note = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_survey_field_reviews", x => x.review_id);
                    table.ForeignKey(
                        name: "fk_survey_field_reviews_extractions",
                        column: x => x.extraction_id,
                        principalTable: "survey_extractions",
                        principalColumn: "extraction_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_survey_field_reviews_projects",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_survey_field_reviews_users",
                        column: x => x.reviewed_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_project_location_pins_updated_by",
                table: "project_location_pins",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ix_survey_field_reviews_extraction_id",
                table: "survey_field_reviews",
                column: "extraction_id");

            migrationBuilder.CreateIndex(
                name: "ix_survey_field_reviews_project_id",
                table: "survey_field_reviews",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_survey_field_reviews_reviewed_by",
                table: "survey_field_reviews",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "ux_survey_field_reviews_version",
                table: "survey_field_reviews",
                columns: new[] { "survey_id", "version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_location_pins");

            migrationBuilder.DropTable(
                name: "survey_field_reviews");
        }
    }
}
