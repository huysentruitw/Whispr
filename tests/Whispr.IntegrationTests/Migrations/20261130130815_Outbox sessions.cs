using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Whispr.IntegrationTests.Migrations
{
    /// <inheritdoc />
    public partial class Outboxsessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SessionId",
                schema: "Application",
                table: "OutboxMessage",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SessionId",
                schema: "Application",
                table: "OutboxMessage");
        }
    }
}
