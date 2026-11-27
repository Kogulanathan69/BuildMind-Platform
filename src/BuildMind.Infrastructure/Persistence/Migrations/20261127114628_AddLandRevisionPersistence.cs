using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLandRevisionPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "land_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    revision_number = table.Column<long>(type: "bigint", nullable: false),
                    geometry_schema_version = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    boundary_geometry_json = table.Column<string>(type: "mediumtext", nullable: false),
                    geometry_hash = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    area_m2 = table.Column<double>(type: "double", nullable: false),
                    perimeter_m = table.Column<double>(type: "double", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    reported_area_original_value = table.Column<double>(type: "double", nullable: true),
                    reported_area_unit = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: true),
                    reported_area_m2 = table.Column<double>(type: "double", nullable: true),
                    reported_area_source_file_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    reported_area_source_page_number = table.Column<int>(type: "int", nullable: true),
                    reported_area_source_reference_text = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    reported_area_review_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    location_locality_id = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    location_locality_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    location_latitude = table.Column<double>(type: "double", nullable: true),
                    location_longitude = table.Column<double>(type: "double", nullable: true),
                    location_source = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    location_verification_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    location_verification_provider = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    location_verified_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_land_revisions", x => x.id);
                    table.CheckConstraint("ck_land_revisions_area", "area_m2 > 0 AND perimeter_m > 0");
                    table.CheckConstraint("ck_land_revisions_geometry_hash_size", "OCTET_LENGTH(geometry_hash) = 32");
                    table.CheckConstraint("ck_land_revisions_geometry_json_valid", "JSON_VALID(boundary_geometry_json)");
                    table.CheckConstraint("ck_land_revisions_location", "(\r\n    location_locality_id IS NULL\r\n    AND location_locality_name IS NULL\r\n    AND location_latitude IS NULL\r\n    AND location_longitude IS NULL\r\n    AND location_source IS NULL\r\n    AND location_verification_status IS NULL\r\n    AND location_verification_provider IS NULL\r\n    AND location_verified_at_utc IS NULL\r\n)\r\nOR\r\n(\r\n    location_locality_name IS NOT NULL\r\n    AND CHAR_LENGTH(TRIM(location_locality_name)) BETWEEN 1 AND 200\r\n    AND (\r\n        location_locality_id IS NULL\r\n        OR CHAR_LENGTH(TRIM(location_locality_id)) BETWEEN 1 AND 100\r\n    )\r\n    AND location_source IS NOT NULL\r\n    AND location_source IN ('UserSelected', 'SurveyDocument', 'GeocodingProvider')\r\n    AND location_verification_status IS NOT NULL\r\n    AND location_verification_status IN ('NotVerified', 'Verified')\r\n    AND (\r\n        (location_latitude IS NULL AND location_longitude IS NULL)\r\n        OR\r\n        (\r\n            location_latitude IS NOT NULL\r\n            AND location_longitude IS NOT NULL\r\n            AND location_latitude BETWEEN -90 AND 90\r\n            AND location_longitude BETWEEN -180 AND 180\r\n        )\r\n    )\r\n    AND (\r\n        (\r\n            location_verification_status = 'NotVerified'\r\n            AND location_verification_provider IS NULL\r\n            AND location_verified_at_utc IS NULL\r\n        )\r\n        OR\r\n        (\r\n            location_verification_status = 'Verified'\r\n            AND location_source = 'GeocodingProvider'\r\n            AND location_verification_provider IS NOT NULL\r\n            AND CHAR_LENGTH(TRIM(location_verification_provider)) BETWEEN 1 AND 100\r\n            AND location_verified_at_utc IS NOT NULL\r\n        )\r\n    )\r\n)");
                    table.CheckConstraint("ck_land_revisions_reported_area", "(\r\n    reported_area_original_value IS NULL\r\n    AND reported_area_unit IS NULL\r\n    AND reported_area_m2 IS NULL\r\n    AND reported_area_source_file_id IS NULL\r\n    AND reported_area_source_page_number IS NULL\r\n    AND reported_area_source_reference_text IS NULL\r\n    AND reported_area_review_status IS NULL\r\n)\r\nOR\r\n(\r\n    reported_area_original_value IS NOT NULL\r\n    AND reported_area_original_value > 0\r\n    AND reported_area_unit IS NOT NULL\r\n    AND reported_area_unit IN ('M2', 'FT2', 'Unknown')\r\n    AND reported_area_source_file_id IS NOT NULL\r\n    AND reported_area_review_status IS NOT NULL\r\n    AND reported_area_review_status IN\r\n        ('Unreviewed', 'ManualReviewRequired', 'ManuallyReviewed')\r\n    AND (\r\n        (\r\n            reported_area_unit = 'Unknown'\r\n            AND reported_area_m2 IS NULL\r\n        )\r\n        OR\r\n        (\r\n            reported_area_unit IN ('M2', 'FT2')\r\n            AND reported_area_m2 IS NOT NULL\r\n            AND reported_area_m2 > 0\r\n        )\r\n    )\r\n    AND (\r\n        reported_area_source_page_number IS NULL\r\n        OR reported_area_source_page_number > 0\r\n    )\r\n)");
                    table.CheckConstraint("ck_land_revisions_revision_number", "revision_number > 0");
                    table.ForeignKey(
                        name: "fk_land_revisions_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ux_land_revisions_project_id_revision_number",
                table: "land_revisions",
                columns: new[] { "project_id", "revision_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "land_revisions");
        }
    }
}
