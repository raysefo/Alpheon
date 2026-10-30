using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforceSingleActiveExchangeConnection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExchangeConnections_WorkspaceId_Provider_Environment_AccountLabel",
                table: "ExchangeConnections");

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeConnections_WorkspaceId_Provider_Environment",
                table: "ExchangeConnections",
                columns: new[] { "WorkspaceId", "Provider", "Environment" },
                unique: true,
                filter: "[RevokedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExchangeConnections_WorkspaceId_Provider_Environment",
                table: "ExchangeConnections");

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeConnections_WorkspaceId_Provider_Environment_AccountLabel",
                table: "ExchangeConnections",
                columns: new[] { "WorkspaceId", "Provider", "Environment", "AccountLabel" });
        }
    }
}
