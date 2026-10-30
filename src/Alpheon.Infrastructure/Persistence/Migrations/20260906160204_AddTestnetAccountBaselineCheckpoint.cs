using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestnetAccountBaselineCheckpoint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TestnetAccountCheckpoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeploymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExchangeConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MarketType = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    BaselineJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BaselineHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    LatestJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    LatestHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: true),
                    DifferenceCount = table.Column<int>(type: "int", nullable: false),
                    CapturedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CapturedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestnetAccountCheckpoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestnetAccountCheckpoints_Deployments_DeploymentId",
                        column: x => x.DeploymentId,
                        principalTable: "Deployments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TestnetAccountCheckpoints_ExchangeConnections_ExchangeConnectionId",
                        column: x => x.ExchangeConnectionId,
                        principalTable: "ExchangeConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TestnetAccountCheckpoints_DeploymentId",
                table: "TestnetAccountCheckpoints",
                column: "DeploymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestnetAccountCheckpoints_ExchangeConnectionId",
                table: "TestnetAccountCheckpoints",
                column: "ExchangeConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestnetAccountCheckpoints_WorkspaceId_State",
                table: "TestnetAccountCheckpoints",
                columns: new[] { "WorkspaceId", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TestnetAccountCheckpoints");
        }
    }
}
