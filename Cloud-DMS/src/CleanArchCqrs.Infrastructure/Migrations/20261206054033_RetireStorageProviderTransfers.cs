using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RetireStorageProviderTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Reject removal before changing persistent schema if old transfers still own data/reservations.
            migrationBuilder.Sql("DROP TEMPORARY TABLE IF EXISTS __StorageTransferRetirementGuard;");
            migrationBuilder.Sql("CREATE TEMPORARY TABLE __StorageTransferRetirementGuard (Safe tinyint NOT NULL, CONSTRAINT CK_StorageTransferRetirementSafe CHECK (Safe = 1));");
            migrationBuilder.Sql("""
                INSERT INTO __StorageTransferRetirementGuard (Safe)
                SELECT CASE WHEN
                    EXISTS (SELECT 1 FROM StorageMigrationJobs WHERE Participating = 1 OR Maintenance = 1
                        OR State NOT IN ('Draft','Completed','CompletedPartial','Cancelled'))
                    OR EXISTS (SELECT 1 FROM StorageProviders WHERE MigrationReservedBytes <> 0
                        OR MigrationReservedGrantBytes <> 0 OR MigrationRetainedBytes <> 0)
                    THEN 0 ELSE 1 END;
                """);
            migrationBuilder.Sql("DROP TEMPORARY TABLE __StorageTransferRetirementGuard;");
            migrationBuilder.RenameTable(name: "StorageMigrationGate", newName: "StorageOperationGate");
            migrationBuilder.DropTable(
                name: "StorageMigrationItems");

            migrationBuilder.DropTable(
                name: "StorageMigrationProviderLocks");

            migrationBuilder.DropTable(
                name: "StorageMigrationTenants");

            migrationBuilder.DropTable(
                name: "StorageMigrationJobs");

            migrationBuilder.DropColumn(
                name: "MigrationReadOnly",
                table: "StorageProviders");

            migrationBuilder.DropColumn(
                name: "MigrationReservedBytes",
                table: "StorageProviders");

            migrationBuilder.DropColumn(
                name: "MigrationReservedGrantBytes",
                table: "StorageProviders");

            migrationBuilder.DropColumn(
                name: "MigrationRetainedBytes",
                table: "StorageProviders");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameTable(name: "StorageOperationGate", newName: "StorageMigrationGate");
            migrationBuilder.AddColumn<bool>(
                name: "MigrationReadOnly",
                table: "StorageProviders",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "MigrationReservedBytes",
                table: "StorageProviders",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "MigrationReservedGrantBytes",
                table: "StorageProviders",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "MigrationRetainedBytes",
                table: "StorageProviders",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "StorageMigrationItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    ConfirmedBytes = table.Column<long>(type: "bigint", nullable: false),
                    ContentType = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DestinationKey = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DocumentVersion = table.Column<long>(type: "bigint", nullable: false),
                    ErrorCode = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FileId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    IsArtifact = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    JobId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ParentKey = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProtectedSession = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RetryAfter = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    Sha256 = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    SourceDeleted = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SourceFingerprint = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceKey = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    State = table.Column<string>(type: "varchar(255)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TenantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageMigrationItems", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "StorageMigrationJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CleanupAfter = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    CleanupAuthorized = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DestinationConfigHash = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DestinationIdentity = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DestinationProviderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ErrorCode = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    GrantBytes = table.Column<long>(type: "bigint", nullable: false),
                    InventoryHash = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LeaseOwner = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    Maintenance = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Participating = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ProbeCleaned = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ProbeKey = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProbeVerified = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    RequestKey = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedBy = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ReservedBytes = table.Column<long>(type: "bigint", nullable: false),
                    ReservedGrantBytes = table.Column<long>(type: "bigint", nullable: false),
                    ResumeState = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SourceConfigHash = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceIdentity = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceProviderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    State = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageMigrationJobs", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "StorageMigrationTenants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CutOver = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    JobId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TenantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageMigrationTenants", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "StorageMigrationProviderLocks",
                columns: table => new
                {
                    ProviderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    JobId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageMigrationProviderLocks", x => x.ProviderId);
                    table.ForeignKey(
                        name: "FK_StorageMigrationProviderLocks_StorageMigrationJobs_JobId",
                        column: x => x.JobId,
                        principalTable: "StorageMigrationJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageMigrationProviderLocks_StorageProviders_ProviderId",
                        column: x => x.ProviderId,
                        principalTable: "StorageProviders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_StorageMigrationItems_JobId_State",
                table: "StorageMigrationItems",
                columns: new[] { "JobId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageMigrationItems_JobId_TenantId_SourceKey",
                table: "StorageMigrationItems",
                columns: new[] { "JobId", "TenantId", "SourceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageMigrationJobs_Participating_Maintenance",
                table: "StorageMigrationJobs",
                columns: new[] { "Participating", "Maintenance" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageMigrationJobs_RequestKey",
                table: "StorageMigrationJobs",
                column: "RequestKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageMigrationProviderLocks_JobId",
                table: "StorageMigrationProviderLocks",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageMigrationTenants_JobId_TenantId",
                table: "StorageMigrationTenants",
                columns: new[] { "JobId", "TenantId" },
                unique: true);
        }
    }
}
