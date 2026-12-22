using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <summary>Adds background_agents: one row per agent started in the background, naming the
///     session whose statusline its spend rolls into. Keyed by the background agent's own
///     session id, with an index on the parent so the rollup walk follows it.</summary>
/// <inheritdoc />
public partial class _20261222015204_AddBackgroundAgentLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "background_agents",
            columns: table => new
            {
                agent_session_id = table.Column<string>(type: "TEXT", nullable: false),
                parent_session_id = table.Column<string>(type: "TEXT", nullable: false),
                created_at = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_background_agents", x => x.agent_session_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_background_agents_parent",
            table: "background_agents",
            column: "parent_session_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "background_agents");
    }
}
