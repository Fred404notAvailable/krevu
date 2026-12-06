using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Krevu.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ToolAuditResult : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ResultSummary",
                table: "ToolAudit",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ResultSummary",
                table: "ToolAudit");
        }
    }
}
