using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionLifecycleEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancellationRequestedAt",
                table: "WorkspaceSubscriptions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingProviderSubscriptionReference",
                table: "WorkspaceSubscriptions",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RenewalStoppedAt",
                table: "WorkspaceSubscriptions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PeriodEnd",
                table: "PaymentProviderEvents",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PeriodStart",
                table: "PaymentProviderEvents",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderOrderHash",
                table: "PaymentProviderEvents",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CancellationRequestedAt",
                table: "WorkspaceSubscriptions");

            migrationBuilder.DropColumn(
                name: "PendingProviderSubscriptionReference",
                table: "WorkspaceSubscriptions");

            migrationBuilder.DropColumn(
                name: "RenewalStoppedAt",
                table: "WorkspaceSubscriptions");

            migrationBuilder.DropColumn(
                name: "PeriodEnd",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "PeriodStart",
                table: "PaymentProviderEvents");

            migrationBuilder.DropColumn(
                name: "ProviderOrderHash",
                table: "PaymentProviderEvents");
        }
    }
}
