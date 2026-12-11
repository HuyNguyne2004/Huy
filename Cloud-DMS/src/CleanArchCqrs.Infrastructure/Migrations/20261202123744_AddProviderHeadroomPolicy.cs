using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProviderHeadroomPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "HeadroomCapBytes",
                table: "StorageProviders",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HeadroomPercent",
                table: "StorageProviders",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HeadroomCapBytes",
                table: "StorageProviders");

            migrationBuilder.DropColumn(
                name: "HeadroomPercent",
                table: "StorageProviders");
        }
    }
}
