using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDurableJobsMustChangePasswordAndEntitlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "must_change_password",
                table: "users",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "claimed_at_utc",
                table: "generation_jobs",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "claimed_by_instance",
                table: "generation_jobs",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "queued_work_json",
                table: "generation_jobs",
                type: "mediumtext",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "subscription_entitlements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    plan_code = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    remaining_report_credits = table.Column<int>(type: "int", nullable: true),
                    valid_from_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    payment_reference = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    granted_by_actor_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    row_version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_entitlements", x => x.id);
                    table.ForeignKey(
                        name: "fk_subscription_entitlements_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_entitlements_user_status",
                table: "subscription_entitlements",
                columns: new[] { "user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_subscription_entitlements_user_payment_ref",
                table: "subscription_entitlements",
                columns: new[] { "user_id", "payment_reference" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subscription_entitlements");

            migrationBuilder.DropColumn(
                name: "must_change_password",
                table: "users");

            migrationBuilder.DropColumn(
                name: "claimed_at_utc",
                table: "generation_jobs");

            migrationBuilder.DropColumn(
                name: "claimed_by_instance",
                table: "generation_jobs");

            migrationBuilder.DropColumn(
                name: "queued_work_json",
                table: "generation_jobs");
        }
    }
}
