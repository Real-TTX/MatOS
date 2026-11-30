using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatOS.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AppBuilder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BuiltApp",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Slug = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: false),
                    Stack = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    UseMatUi = table.Column<bool>(type: "INTEGER", nullable: false),
                    UseIdentity = table.Column<bool>(type: "INTEGER", nullable: false),
                    UseAi = table.Column<bool>(type: "INTEGER", nullable: false),
                    UseMail = table.Column<bool>(type: "INTEGER", nullable: false),
                    UseNotify = table.Column<bool>(type: "INTEGER", nullable: false),
                    UsePlatform = table.Column<bool>(type: "INTEGER", nullable: false),
                    SourceVolume = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    CurrentVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    ManifestJson = table.Column<string>(type: "TEXT", nullable: true),
                    IconSvg = table.Column<string>(type: "TEXT", nullable: true),
                    InstalledAppId = table.Column<long>(type: "INTEGER", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreateUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdateState = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BuiltApp", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BuiltVersion",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BuiltAppId = table.Column<long>(type: "INTEGER", nullable: false),
                    Number = table.Column<int>(type: "INTEGER", nullable: false),
                    Prompt = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: false),
                    BasedOn = table.Column<int>(type: "INTEGER", nullable: true),
                    RestoredFrom = table.Column<int>(type: "INTEGER", nullable: true),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    JobId = table.Column<long>(type: "INTEGER", nullable: true),
                    Image = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ManifestJson = table.Column<string>(type: "TEXT", nullable: true),
                    FileCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ChangedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Tokens = table.Column<int>(type: "INTEGER", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreateUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdateState = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BuiltVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BuiltVersion_BuiltApp_BuiltAppId",
                        column: x => x.BuiltAppId,
                        principalTable: "BuiltApp",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BuiltApp_Slug",
                table: "BuiltApp",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BuiltVersion_BuiltAppId_Number",
                table: "BuiltVersion",
                columns: new[] { "BuiltAppId", "Number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BuiltVersion");

            migrationBuilder.DropTable(
                name: "BuiltApp");
        }
    }
}
