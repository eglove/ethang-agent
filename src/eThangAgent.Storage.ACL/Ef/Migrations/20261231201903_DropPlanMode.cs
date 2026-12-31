using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <inheritdoc />
public partial class _20261231201903_DropPlanMode : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "plan_mode",
            table: "agents");

        migrationBuilder.AlterColumn<int>(
            name: "attempts",
            table: "agents",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "INTEGER");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<int>(
            name: "attempts",
            table: "agents",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(int),
            oldType: "INTEGER",
            oldDefaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "plan_mode",
            table: "agents",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }
}
