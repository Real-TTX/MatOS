using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatOS.Core.Data.Migrations
{
    /// <summary>
    /// MatAi is an engine now (EngineIds.MatAi, <c>core: true</c>, role <c>ai</c>): an install of it from the time it was an app of the store becomes the engine
    /// as it is, without a reinstall. The next deploy writes the same from the catalog (AppService.BuildSpecAsync); until then the app list and the uninstall
    /// already treat it as a part of MatOS.
    /// </summary>
    public partial class MatAiEngine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"InstalledApp\" SET \"IsCore\" = 1, \"Role\" = 'ai' WHERE \"CatalogId\" = 'matai';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"InstalledApp\" SET \"IsCore\" = 0, \"Role\" = 'app' WHERE \"CatalogId\" = 'matai';");
        }
    }
}
