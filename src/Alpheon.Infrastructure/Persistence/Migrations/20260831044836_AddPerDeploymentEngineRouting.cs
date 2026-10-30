using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPerDeploymentEngineRouting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EngineInstances_WorkspaceId",
                table: "EngineInstances");

            migrationBuilder.AddColumn<Guid>(
                name: "ActiveEngineInstanceId",
                table: "Workspaces",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Workspaces_ActiveEngineInstanceId",
                table: "Workspaces",
                column: "ActiveEngineInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_EngineInstances_WorkspaceId",
                table: "EngineInstances",
                column: "WorkspaceId");

            migrationBuilder.AddForeignKey(
                name: "FK_Workspaces_EngineInstances_ActiveEngineInstanceId",
                table: "Workspaces",
                column: "ActiveEngineInstanceId",
                principalTable: "EngineInstances",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Workspaces_EngineInstances_ActiveEngineInstanceId",
                table: "Workspaces");

            migrationBuilder.DropIndex(
                name: "IX_Workspaces_ActiveEngineInstanceId",
                table: "Workspaces");

            migrationBuilder.DropIndex(
                name: "IX_EngineInstances_WorkspaceId",
                table: "EngineInstances");

            migrationBuilder.DropColumn(
                name: "ActiveEngineInstanceId",
                table: "Workspaces");

            migrationBuilder.CreateIndex(
                name: "IX_EngineInstances_WorkspaceId",
                table: "EngineInstances",
                column: "WorkspaceId",
                unique: true);
        }
    }
}
