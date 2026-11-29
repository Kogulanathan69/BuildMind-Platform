using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRegulatoryConstraintsAndProjectIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_idempotency_keys",
                columns: table => new
                {
                    owner_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    idempotency_key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    request_fingerprint = table.Column<string>(type: "char(64)", fixedLength: true, maxLength: 64, nullable: false),
                    project_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_idempotency_keys", x => new { x.owner_id, x.idempotency_key });
                    table.ForeignKey(
                        name: "fk_project_idempotency_keys_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_project_idempotency_keys_users_owner_id",
                        column: x => x.owner_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "regulatory_constraint_sets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    constraint_key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    jurisdiction = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    rule_set_version = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    document_json = table.Column<string>(type: "mediumtext", nullable: false),
                    provenance = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    approved_by = table.Column<Guid>(type: "char(36)", nullable: false),
                    approved_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_regulatory_constraint_sets", x => x.id);
                    table.ForeignKey(
                        name: "fk_regulatory_constraint_sets_users_approved_by",
                        column: x => x.approved_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_project_idempotency_keys_project_id",
                table: "project_idempotency_keys",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_regulatory_constraint_sets_approved_by",
                table: "regulatory_constraint_sets",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_regulatory_constraint_sets_jurisdiction",
                table: "regulatory_constraint_sets",
                column: "jurisdiction");

            migrationBuilder.CreateIndex(
                name: "ux_regulatory_constraint_sets_key",
                table: "regulatory_constraint_sets",
                column: "constraint_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_idempotency_keys");

            migrationBuilder.DropTable(
                name: "regulatory_constraint_sets");
        }
    }
}
