using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveEmployeeSharedStoreLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Retire implicit department access without changing content IDs, storage or quota.
            migrationBuilder.Sql("""
                UPDATE FileEntries f JOIN DepartmentSharedLinks l ON l.FileEntryId = f.Id
                SET f.AuthorizationVersion = f.AuthorizationVersion + 1, f.UpdatedAt = UTC_TIMESTAMP(6)
                WHERE NOT EXISTS (SELECT 1 FROM DocumentOutboxMessages o WHERE o.TenantId = f.TenantId
                    AND o.IdempotencyKey = CONCAT('retire-dept-shortcut-', f.Id));
                """);
            migrationBuilder.Sql("""
                INSERT INTO DocumentOutboxMessages
                    (Id, TenantId, FileId, DocumentVersion, EventType, IdempotencyKey, Payload, Status,
                     AttemptCount, NextAttemptAt, CreatedAt)
                SELECT UUID(), f.TenantId, f.Id, f.DocumentVersion, 'DocumentPermissionsChanged',
                    CONCAT('retire-dept-shortcut-', f.Id), '{}', 'Pending', 0, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)
                FROM FileEntries f JOIN DepartmentSharedLinks l ON l.FileEntryId = f.Id
                WHERE NOT EXISTS (SELECT 1 FROM DocumentOutboxMessages o WHERE o.TenantId = f.TenantId
                    AND o.IdempotencyKey = CONCAT('retire-dept-shortcut-', f.Id));
                """);
            migrationBuilder.DropTable(
                name: "DepartmentSharedLinks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DepartmentSharedLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    FileEntryId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SharedByUserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TargetFolderId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    TenantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DepartmentSharedLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DepartmentSharedLinks_FileEntries_FileEntryId",
                        column: x => x.FileEntryId,
                        principalTable: "FileEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_DepartmentSharedLinks_DepartmentId_TargetFolderId",
                table: "DepartmentSharedLinks",
                columns: new[] { "DepartmentId", "TargetFolderId" });

            migrationBuilder.CreateIndex(
                name: "IX_DepartmentSharedLinks_FileEntryId",
                table: "DepartmentSharedLinks",
                column: "FileEntryId",
                unique: true);
        }
    }
}
