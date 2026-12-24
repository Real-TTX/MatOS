using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatOS.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class UserLook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Look",
                table: "User",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "matos");

            migrationBuilder.AddColumn<string>(
                name: "LookWallpaper",
                table: "User",
                type: "TEXT",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Look",
                table: "User");

            migrationBuilder.DropColumn(
                name: "LookWallpaper",
                table: "User");
        }
    }
}
