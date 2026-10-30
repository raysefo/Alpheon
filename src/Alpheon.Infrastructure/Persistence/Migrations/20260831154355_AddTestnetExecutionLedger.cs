using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestnetExecutionLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TestnetOrderIntents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeploymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceDeploymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceTradeId = table.Column<long>(type: "bigint", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    ClientOrderId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    PositionId = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Side = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    Action = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    RequestedQuantity = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: false),
                    ReferencePrice = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: false),
                    ReduceOnly = table.Column<bool>(type: "bit", nullable: false),
                    SourceTimestamp = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ExchangeOrderId = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    ExecutedQuantity = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: true),
                    AveragePrice = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: true),
                    LastErrorCode = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FilledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestnetOrderIntents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestnetOrderIntents_Deployments_DeploymentId",
                        column: x => x.DeploymentId,
                        principalTable: "Deployments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TestnetOrderIntents_Deployments_SourceDeploymentId",
                        column: x => x.SourceDeploymentId,
                        principalTable: "Deployments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TestnetReconciliationRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeploymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    State = table.Column<int>(type: "int", nullable: false),
                    IntentCount = table.Column<int>(type: "int", nullable: false),
                    MatchedCount = table.Column<int>(type: "int", nullable: false),
                    MissingCount = table.Column<int>(type: "int", nullable: false),
                    QuantityMismatchCount = table.Column<int>(type: "int", nullable: false),
                    MaximumSlippageBps = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    ResultJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FailureCode = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestnetReconciliationRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestnetReconciliationRuns_Deployments_DeploymentId",
                        column: x => x.DeploymentId,
                        principalTable: "Deployments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_ExchangeConnectionId",
                table: "Deployments",
                column: "ExchangeConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestnetOrderIntents_ClientOrderId",
                table: "TestnetOrderIntents",
                column: "ClientOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestnetOrderIntents_DeploymentId_SourceTradeId",
                table: "TestnetOrderIntents",
                columns: new[] { "DeploymentId", "SourceTradeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestnetOrderIntents_IdempotencyKey",
                table: "TestnetOrderIntents",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestnetOrderIntents_SourceDeploymentId",
                table: "TestnetOrderIntents",
                column: "SourceDeploymentId");

            migrationBuilder.CreateIndex(
                name: "IX_TestnetOrderIntents_State_NextAttemptAt",
                table: "TestnetOrderIntents",
                columns: new[] { "State", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TestnetReconciliationRuns_DeploymentId_StartedAt",
                table: "TestnetReconciliationRuns",
                columns: new[] { "DeploymentId", "StartedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_Deployments_ExchangeConnections_ExchangeConnectionId",
                table: "Deployments",
                column: "ExchangeConnectionId",
                principalTable: "ExchangeConnections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Deployments_ExchangeConnections_ExchangeConnectionId",
                table: "Deployments");

            migrationBuilder.DropTable(
                name: "TestnetOrderIntents");

            migrationBuilder.DropTable(
                name: "TestnetReconciliationRuns");

            migrationBuilder.DropIndex(
                name: "IX_Deployments_ExchangeConnectionId",
                table: "Deployments");
        }
    }
}
