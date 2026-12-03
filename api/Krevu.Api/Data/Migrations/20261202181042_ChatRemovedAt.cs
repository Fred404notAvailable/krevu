using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Krevu.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChatRemovedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RemovedAt",
                table: "Chats",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RemovedAt",
                table: "Chats");
        }
    }
}
