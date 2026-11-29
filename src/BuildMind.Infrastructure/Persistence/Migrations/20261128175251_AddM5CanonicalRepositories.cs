using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddM5CanonicalRepositories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "state_payload",
                table: "preliminary_reports",
                type: "mediumtext",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "state_sha256",
                table: "preliminary_reports",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "state_version",
                table: "preliminary_reports",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AlterColumn<Guid>(
                name: "report_id",
                table: "architect_requests",
                type: "char(36)",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "char(36)");

            migrationBuilder.AddColumn<string>(
                name: "state_payload",
                table: "architect_requests",
                type: "mediumtext",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "state_sha256",
                table: "architect_requests",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "state_version",
                table: "architect_requests",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateTable(
                name: "m5_requirement_mutation_receipts",
                columns: table => new
                {
                    operation_key = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false),
                    project_key = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false),
                    actor_key = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false),
                    authorization_version = table.Column<long>(type: "bigint", nullable: false),
                    fingerprint = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false),
                    revision_key = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false),
                    fingerprint_profile = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_m5_requirement_mutation_receipts", x => x.operation_key);
                    table.CheckConstraint("ck_m5_requirement_receipt_version", "authorization_version > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_m5_requirement_receipt_project",
                table: "m5_requirement_mutation_receipts",
                column: "project_key");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "m5_requirement_mutation_receipts");

            migrationBuilder.DropColumn(
                name: "state_payload",
                table: "preliminary_reports");

            migrationBuilder.DropColumn(
                name: "state_sha256",
                table: "preliminary_reports");

            migrationBuilder.DropColumn(
                name: "state_version",
                table: "preliminary_reports");

            migrationBuilder.DropColumn(
                name: "state_payload",
                table: "architect_requests");

            migrationBuilder.DropColumn(
                name: "state_sha256",
                table: "architect_requests");

            migrationBuilder.DropColumn(
                name: "state_version",
                table: "architect_requests");

            migrationBuilder.AlterColumn<Guid>(
                name: "report_id",
                table: "architect_requests",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "char(36)",
                oldNullable: true);
        }
    }
}
