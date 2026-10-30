using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenPaymentWebhookOrdering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastProviderEventKey",
                table: "WorkspaceSubscriptions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastProviderEventTime",
                table: "WorkspaceSubscriptions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Applied",
                table: "PaymentProviderEvents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProviderEventTime",
                table: "PaymentProviderEvents",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceId",
                table: "PaymentProviderEvents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceSubscriptionId",
                table: "PaymentProviderEvents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentProviderEvents_WorkspaceId_ProviderEventTime",
                table: "PaymentProviderEvents",
                columns: new[] { "WorkspaceId", "ProviderEventTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentProviderEvents_WorkspaceId_ProviderEventTime",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "LastProviderEventKey",
                table: "WorkspaceSubscriptions");

            migrationBuilder.DropColumn(
                name: "LastProviderEventTime",
                table: "WorkspaceSubscriptions");

            migrationBuilder.DropColumn(
                name: "Applied",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "ProviderEventTime",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "WorkspaceSubscriptionId",
                table: "PaymentProviderEvents");
        }
    }
}
