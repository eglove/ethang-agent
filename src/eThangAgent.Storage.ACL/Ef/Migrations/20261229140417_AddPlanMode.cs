using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <inheritdoc />
public partial class _20261229140417_AddPlanMode : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "plan_mode",
            table: "agents",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "plan_mode",
            table: "agents");
    }
}
