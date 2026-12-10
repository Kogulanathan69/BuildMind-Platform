using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuildMind.Infrastructure.Persistence.Migrations
{
    /// <summary>Records how a confirmed boundary's metric scale was established (null = not stated).</summary>
    [DbContext(typeof(BuildMindDbContext))]
    [Migration("20261207090000_AddLandMeasurementBasis")]
    public partial class AddLandMeasurementBasis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "measurement_basis",
                table: "land_revisions",
                type: "varchar(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "measurement_basis",
                table: "land_revisions");
        }
    }
}
