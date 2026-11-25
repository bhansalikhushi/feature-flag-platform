using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FeatureFlags.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddFlagRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Rules",
                table: "FlagStates",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Rules",
                table: "FlagStates");
        }
    }
}
