using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Krevu.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunResume : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RecoverPending",
                table: "Runs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ResumePhase",
                table: "Runs",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecoverPending",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "ResumePhase",
                table: "Runs");
        }
    }
}
