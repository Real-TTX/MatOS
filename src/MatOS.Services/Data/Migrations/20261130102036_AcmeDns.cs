using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatOS.Services.Data.Migrations
{
    /// <inheritdoc />
    public partial class AcmeDns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AcmeForKeyHash",
                table: "Instance",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcmeKeyHash",
                table: "Instance",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcmeUser",
                table: "Instance",
                type: "TEXT",
                maxLength: 36,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CertificateChallenges",
                table: "ApiDay",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_Instance_AcmeUser",
                table: "Instance",
                column: "AcmeUser",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Instance_AcmeUser",
                table: "Instance");

            migrationBuilder.DropColumn(
                name: "AcmeForKeyHash",
                table: "Instance");

            migrationBuilder.DropColumn(
                name: "AcmeKeyHash",
                table: "Instance");

            migrationBuilder.DropColumn(
                name: "AcmeUser",
                table: "Instance");

            migrationBuilder.DropColumn(
                name: "CertificateChallenges",
                table: "ApiDay");
        }
    }
}
