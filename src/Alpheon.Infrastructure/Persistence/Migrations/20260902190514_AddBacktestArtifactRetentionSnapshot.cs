using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBacktestArtifactRetentionSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArtifactRetainUntil",
                table: "BacktestRuns",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArtifactsDeletedAt",
                table: "BacktestRuns",
                type: "datetimeoffset",
                nullable: true);

            // Eski koşuların hangi planla üretildiğine dair değişmez bir saklama
            // snapshotı yoktu. Dosyaları aniden erişilemez kılmamak için mevcut
            // kayıtları kuyruk tarihinden 365 gün veya geçişten 30 gün sonrasından
            // daha ileri olan tarihe kadar koruruz.
            migrationBuilder.Sql("""
                DECLARE @GraceUntil datetimeoffset = DATEADD(day, 30, SYSDATETIMEOFFSET());
                UPDATE [BacktestRuns]
                SET [ArtifactRetainUntil] = CASE
                    WHEN DATEADD(day, 365, [QueuedAt]) > @GraceUntil
                    THEN DATEADD(day, 365, [QueuedAt]) ELSE @GraceUntil END
                WHERE [ArtifactRetainUntil] IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ArtifactRetainUntil",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "ArtifactsDeletedAt",
                table: "BacktestRuns");
        }
    }
}
