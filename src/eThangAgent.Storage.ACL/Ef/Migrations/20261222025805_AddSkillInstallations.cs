using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <inheritdoc />
public partial class _20261222025805_AddSkillInstallations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "skill_installations",
            columns: table => new
            {
                id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                kind = table.Column<string>(type: "TEXT", nullable: false),
                name = table.Column<string>(type: "TEXT", nullable: false),
                scope = table.Column<string>(type: "TEXT", nullable: false),
                workspace_id = table.Column<string>(type: "TEXT", nullable: true),
                target_path = table.Column<string>(type: "TEXT", nullable: true),
                source_address = table.Column<string>(type: "TEXT", nullable: false),
                installed_by = table.Column<string>(type: "TEXT", nullable: false),
                installed_at = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_skill_installations", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ux_skill_installations_artifact",
            table: "skill_installations",
            columns: new[] { "kind", "name", "workspace_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "skill_installations");
    }
}
