using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatOS.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BuilderConversation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChecksJson",
                table: "BuiltVersion",
                type: "TEXT",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Context",
                table: "BuiltVersion",
                type: "TEXT",
                maxLength: 24000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Fixes",
                table: "BuiltVersion",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SwitchesJson",
                table: "BuiltVersion",
                type: "TEXT",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AppliedVersion",
                table: "BuiltApp",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "AutoApply",
                table: "BuiltApp",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "IconLocked",
                table: "BuiltApp",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "LocksJson",
                table: "BuiltApp",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "BuiltApp",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BuiltMessage",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BuiltAppId = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 24000, nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    QuestionsJson = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    SuggestionsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    JobId = table.Column<long>(type: "INTEGER", nullable: true),
                    Tokens = table.Column<int>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    BuiltAs = table.Column<int>(type: "INTEGER", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreateUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateUserId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdateState = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BuiltMessage", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BuiltMessage_BuiltApp_BuiltAppId",
                        column: x => x.BuiltAppId,
                        principalTable: "BuiltApp",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BuiltMessage_BuiltAppId",
                table: "BuiltMessage",
                column: "BuiltAppId");

            // An app installed before: it runs the version it was on.
            migrationBuilder.Sql("UPDATE \"BuiltApp\" SET \"AppliedVersion\" = \"CurrentVersion\" WHERE \"InstalledAppId\" IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BuiltMessage");

            migrationBuilder.DropColumn(
                name: "ChecksJson",
                table: "BuiltVersion");

            migrationBuilder.DropColumn(
                name: "Context",
                table: "BuiltVersion");

            migrationBuilder.DropColumn(
                name: "Fixes",
                table: "BuiltVersion");

            migrationBuilder.DropColumn(
                name: "SwitchesJson",
                table: "BuiltVersion");

            migrationBuilder.DropColumn(
                name: "AppliedVersion",
                table: "BuiltApp");

            migrationBuilder.DropColumn(
                name: "AutoApply",
                table: "BuiltApp");

            migrationBuilder.DropColumn(
                name: "IconLocked",
                table: "BuiltApp");

            migrationBuilder.DropColumn(
                name: "LocksJson",
                table: "BuiltApp");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "BuiltApp");
        }
    }
}
