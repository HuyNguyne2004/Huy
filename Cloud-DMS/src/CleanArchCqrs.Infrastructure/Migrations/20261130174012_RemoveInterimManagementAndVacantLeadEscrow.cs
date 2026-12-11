using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveInterimManagementAndVacantLeadEscrow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InterimManagedByUserId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "InterimStartedAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "IsInterimManaged",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "VacantAdminUserId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "InterimHandoverFolderId",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "VacantLeadQuotaBytes",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "VacantLeadUserId",
                table: "Departments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "InterimManagedByUserId",
                table: "Tenants",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "InterimStartedAt",
                table: "Tenants",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsInterimManaged",
                table: "Tenants",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "VacantAdminUserId",
                table: "Tenants",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "InterimHandoverFolderId",
                table: "Departments",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<long>(
                name: "VacantLeadQuotaBytes",
                table: "Departments",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VacantLeadUserId",
                table: "Departments",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");
        }
    }
}
