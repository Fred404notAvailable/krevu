using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Krevu.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunEval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Eval",
                table: "Runs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Eval",
                table: "Runs");
        }
    }
}
