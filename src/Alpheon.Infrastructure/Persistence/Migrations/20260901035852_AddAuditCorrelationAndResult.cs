using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditCorrelationAndResult : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "AuditLogs",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResultCode",
                table: "AuditLogs",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE [AuditLogs]
                SET [CorrelationId] = LOWER(REPLACE(CONVERT(nvarchar(36), NEWID()), '-', '')),
                    [ResultCode] = CASE
                        WHEN [Action] LIKE '%.blocked' THEN 'BLOCKED'
                        WHEN [Action] LIKE '%.rejected' THEN 'REJECTED'
                        WHEN [Action] LIKE '%.difference' THEN 'ATTENTION'
                        ELSE 'SUCCEEDED'
                    END;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "CorrelationId",
                table: "AuditLogs",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ResultCode",
                table: "AuditLogs",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(32)",
                oldMaxLength: 32,
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "ResultCode",
                table: "AuditLogs");
        }
    }
}
