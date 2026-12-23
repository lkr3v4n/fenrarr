using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fenrarr.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HistoryRetentionDays",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 90);

            migrationBuilder.AddColumn<bool>(
                name: "ArchivePresent",
                table: "Jobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // The next scan corrects it.

            migrationBuilder.CreateTable(
                name: "Admin",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    PasswordHash = table.Column<string>(type: "TEXT", nullable: false),
                    SecurityStamp = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Admin", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Admin");

            migrationBuilder.DropColumn(
                name: "HistoryRetentionDays",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "ArchivePresent",
                table: "Jobs");
        }
    }
}
