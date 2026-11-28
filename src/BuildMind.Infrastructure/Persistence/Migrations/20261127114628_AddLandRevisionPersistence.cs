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
            migrationBuilder.AddColumn<string>(
                name: "geometry_schema_version",
                table: "land_revisions",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "metric-land/0.1-draft");

            migrationBuilder.AddColumn<string>(
                name: "boundary_geometry_json",
                table: "land_revisions",
                type: "mediumtext",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "geometry_hash",
                table: "land_revisions",
                type: "varbinary(32)",
                nullable: true);

            migrationBuilder.Sql(
                "UPDATE land_revisions SET boundary_geometry_json = land_json, geometry_hash = UNHEX(SHA2(land_json, 256));");

            migrationBuilder.AlterColumn<string>(
                name: "boundary_geometry_json",
                table: "land_revisions",
                type: "mediumtext",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "mediumtext",
                oldNullable: true);

            migrationBuilder.AlterColumn<byte[]>(
                name: "geometry_hash",
                table: "land_revisions",
                type: "varbinary(32)",
                nullable: false,
                oldClrType: typeof(byte[]),
                oldType: "varbinary(32)",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_land_revisions_geometry_hash_size",
                table: "land_revisions",
                sql: "OCTET_LENGTH(geometry_hash) = 32");

            migrationBuilder.AddCheckConstraint(
                name: "ck_land_revisions_geometry_json_valid",
                table: "land_revisions",
                sql: "JSON_VALID(boundary_geometry_json)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_land_revisions_geometry_hash_size",
                table: "land_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_land_revisions_geometry_json_valid",
                table: "land_revisions");

            migrationBuilder.DropColumn(
                name: "boundary_geometry_json",
                table: "land_revisions");

            migrationBuilder.DropColumn(
                name: "geometry_hash",
                table: "land_revisions");

            migrationBuilder.DropColumn(
                name: "geometry_schema_version",
                table: "land_revisions");
        }
    }
}
