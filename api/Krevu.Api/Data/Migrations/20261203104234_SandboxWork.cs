using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Krevu.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SandboxWork : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FailingFilesJson",
                table: "Runs",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FailingFilesJson",
                table: "Runs");
        }
    }
}
