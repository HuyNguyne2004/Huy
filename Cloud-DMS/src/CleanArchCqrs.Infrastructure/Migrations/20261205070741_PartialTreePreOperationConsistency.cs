using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PartialTreePreOperationConsistency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "StorageMoveOperations",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Move")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IsStoragePending",
                table: "Folders",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsStoragePending",
                table: "FileEntries",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Kind",
                table: "StorageMoveOperations");

            migrationBuilder.DropColumn(
                name: "IsStoragePending",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "IsStoragePending",
                table: "FileEntries");
        }
    }
}
