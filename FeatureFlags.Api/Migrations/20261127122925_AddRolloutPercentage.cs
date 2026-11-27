using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FeatureFlags.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddRolloutPercentage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RolloutPercentage",
                table: "FlagStates",
                type: "integer",
                nullable: false,
                defaultValue: 100); // existing rows stay fully rolled out
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RolloutPercentage",
                table: "FlagStates");
        }
    }
}
