using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUploadReservationReleaseMarkers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CleanupObjectKey",
                table: "FileUploadSessions",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "QuotaReleasedAt",
                table: "FileUploadSessions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StorageReservationReleasedAt",
                table: "FileUploadSessions",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CleanupObjectKey",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "QuotaReleasedAt",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "StorageReservationReleasedAt",
                table: "FileUploadSessions");
        }
    }
}
