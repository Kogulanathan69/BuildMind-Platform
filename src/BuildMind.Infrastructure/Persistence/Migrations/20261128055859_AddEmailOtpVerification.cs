using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailOtpVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "email_verified_at_utc",
                table: "users",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "email_otp_challenges",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    challenge_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    protected_code = table.Column<string>(type: "char(64)", fixedLength: true, maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    consumed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    failed_attempts = table.Column<int>(type: "int", nullable: false),
                    window_failed_attempts = table.Column<int>(type: "int", nullable: false),
                    resend_count = table.Column<int>(type: "int", nullable: false),
                    window_started_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    next_send_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_otp_challenges", x => x.user_id);
                    table.ForeignKey(
                        name: "fk_email_otp_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ux_email_otp_challenge_id",
                table: "email_otp_challenges",
                column: "challenge_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_otp_challenges");

            migrationBuilder.DropColumn(
                name: "email_verified_at_utc",
                table: "users");
        }
    }
}
