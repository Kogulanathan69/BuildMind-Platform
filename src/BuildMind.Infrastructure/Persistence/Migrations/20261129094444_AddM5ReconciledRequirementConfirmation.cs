using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddM5ReconciledRequirementConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "requirement_confirmations");
        }
    }
}
