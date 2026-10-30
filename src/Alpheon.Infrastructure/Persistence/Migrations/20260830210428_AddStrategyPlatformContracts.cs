using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStrategyPlatformContracts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExchangeConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AccountLabel = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Environment = table.Column<int>(type: "int", nullable: false),
                    VaultSecretReference = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    GrantedCapabilitiesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HealthState = table.Column<int>(type: "int", nullable: false),
                    LastValidatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastSuccessfulCallAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InstrumentCatalog",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Environment = table.Column<int>(type: "int", nullable: false),
                    MarketType = table.Column<int>(type: "int", nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    BaseAsset = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    QuoteAsset = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    SettlementAsset = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ContractType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TickSize = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: false),
                    StepSize = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: false),
                    MinimumQuantity = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: false),
                    MinimumNotional = table.Column<decimal>(type: "decimal(38,18)", precision: 38, scale: 18, nullable: false),
                    MetadataVersion = table.Column<long>(type: "bigint", nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstrumentCatalog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InstrumentSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CatalogVersion = table.Column<long>(type: "bigint", nullable: false),
                    InstrumentIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FilterConfigJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SnapshotHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    AsOf = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstrumentSnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ParameterDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    Label = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Category = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false),
                    DataType = table.Column<int>(type: "int", nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    Precision = table.Column<int>(type: "int", nullable: true),
                    DefaultValueJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AllowedValuesJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MinimumValueJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MaximumValueJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    StepValueJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ServerValidatorKey = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    ExposureTier = table.Column<int>(type: "int", nullable: false),
                    RequiredPlanFeature = table.Column<int>(type: "int", nullable: false),
                    VisibleWhenJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RequiresJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ConflictsWithJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RequiresBacktest = table.Column<bool>(type: "bit", nullable: false),
                    RequiresPaperRestart = table.Column<bool>(type: "bit", nullable: false),
                    DeprecatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReplacementKey = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ParameterDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StrategyDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    OwnerUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ArchivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StrategyDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StrategyVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StrategyDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionNumber = table.Column<int>(type: "int", nullable: false),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    EngineVersion = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CanonicalConfigJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ConfigHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    InstrumentSnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    SupersedesVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ChangeNote = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StrategyVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StrategyVersions_StrategyDefinitions_StrategyDefinitionId",
                        column: x => x.StrategyDefinitionId,
                        principalTable: "StrategyDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StrategyVersions_StrategyVersions_SupersedesVersionId",
                        column: x => x.SupersedesVersionId,
                        principalTable: "StrategyVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BacktestRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StrategyVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ConfigHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    EngineVersion = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DataSetId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DataHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    StartAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    InstrumentSnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CostModelSnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RandomSeed = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    QueuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    WorkerId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    FailureCode = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MetricsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    GateResultsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ArtifactManifestJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TradeLedgerHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: true),
                    SignalLedgerHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: true),
                    ComparisonGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BacktestRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BacktestRuns_StrategyVersions_StrategyVersionId",
                        column: x => x.StrategyVersionId,
                        principalTable: "StrategyVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Deployments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    StrategyVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    EngineInstanceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ExchangeConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    InstrumentSnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SettlementAsset = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    BacktestRunId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PriorDeploymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GateEvaluationJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ApprovedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastHeartbeatAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StopReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    LastReconciliationAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Deployments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Deployments_Deployments_PriorDeploymentId",
                        column: x => x.PriorDeploymentId,
                        principalTable: "Deployments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Deployments_StrategyVersions_StrategyVersionId",
                        column: x => x.StrategyVersionId,
                        principalTable: "StrategyVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_ComparisonGroupId",
                table: "BacktestRuns",
                column: "ComparisonGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_StrategyVersionId",
                table: "BacktestRuns",
                column: "StrategyVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_WorkspaceId_State_QueuedAt",
                table: "BacktestRuns",
                columns: new[] { "WorkspaceId", "State", "QueuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_PriorDeploymentId",
                table: "Deployments",
                column: "PriorDeploymentId");

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_StrategyVersionId",
                table: "Deployments",
                column: "StrategyVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_WorkspaceId_State_Mode",
                table: "Deployments",
                columns: new[] { "WorkspaceId", "State", "Mode" });

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeConnections_WorkspaceId_Provider_Environment_AccountLabel",
                table: "ExchangeConnections",
                columns: new[] { "WorkspaceId", "Provider", "Environment", "AccountLabel" });

            migrationBuilder.CreateIndex(
                name: "IX_InstrumentCatalog_Provider_Environment_MarketType_Symbol_MetadataVersion",
                table: "InstrumentCatalog",
                columns: new[] { "Provider", "Environment", "MarketType", "Symbol", "MetadataVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InstrumentSnapshots_WorkspaceId_SnapshotHash",
                table: "InstrumentSnapshots",
                columns: new[] { "WorkspaceId", "SnapshotHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ParameterDefinitions_Key_SchemaVersion",
                table: "ParameterDefinitions",
                columns: new[] { "Key", "SchemaVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StrategyDefinitions_WorkspaceId_Name",
                table: "StrategyDefinitions",
                columns: new[] { "WorkspaceId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_StrategyVersions_StrategyDefinitionId_VersionNumber",
                table: "StrategyVersions",
                columns: new[] { "StrategyDefinitionId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StrategyVersions_SupersedesVersionId",
                table: "StrategyVersions",
                column: "SupersedesVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_StrategyVersions_WorkspaceId_ConfigHash",
                table: "StrategyVersions",
                columns: new[] { "WorkspaceId", "ConfigHash" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BacktestRuns");

            migrationBuilder.DropTable(
                name: "Deployments");

            migrationBuilder.DropTable(
                name: "ExchangeConnections");

            migrationBuilder.DropTable(
                name: "InstrumentCatalog");

            migrationBuilder.DropTable(
                name: "InstrumentSnapshots");

            migrationBuilder.DropTable(
                name: "ParameterDefinitions");

            migrationBuilder.DropTable(
                name: "StrategyVersions");

            migrationBuilder.DropTable(
                name: "StrategyDefinitions");
        }
    }
}
