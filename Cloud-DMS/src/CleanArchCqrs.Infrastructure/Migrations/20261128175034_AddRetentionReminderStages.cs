using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRetentionReminderStages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FileEntries_RetentionCheck",
                table: "FileEntries");

            migrationBuilder.AddColumn<Guid>(
                name: "RelatedFileId",
                table: "Notifications",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "ExpiryReminderStage",
                table: "FileEntries",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileEntries_RetentionCheck",
                table: "FileEntries",
                columns: new[] { "TenantId", "Lifecycle", "ExpiresAt", "ExpiryReminderStage" });

            migrationBuilder.CreateIndex(
                name: "IX_FileEntries_RetentionScan",
                table: "FileEntries",
                columns: new[] { "Lifecycle", "IsDeleted", "ExpiresAt" });

            // Backfill: các tệp đã từng được cảnh báo theo mô hình cũ (ExpiryWarningSentAt != null)
            // được coi như đã nhắc ở mốc 7 ngày, tránh gửi lặp lại mốc 7 trong chu kỳ nhắc mới.
            migrationBuilder.Sql(
                "UPDATE `FileEntries` SET `ExpiryReminderStage` = 7 " +
                "WHERE `ExpiryWarningSentAt` IS NOT NULL AND `ExpiryReminderStage` IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FileEntries_RetentionCheck",
                table: "FileEntries");

            migrationBuilder.DropIndex(
                name: "IX_FileEntries_RetentionScan",
                table: "FileEntries");

            migrationBuilder.DropColumn(
                name: "RelatedFileId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderStage",
                table: "FileEntries");

            migrationBuilder.CreateIndex(
                name: "IX_FileEntries_RetentionCheck",
                table: "FileEntries",
                columns: new[] { "TenantId", "Lifecycle", "ExpiresAt", "ExpiryWarningSentAt" });
        }
    }
}
