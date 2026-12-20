using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <summary>Stamps each watchdog event with the workspace it belongs to, and fills the
///     column for the resource decisions already stored: a governor decision names the
///     conversation it is about, and that conversation's agent record names its workspace.</summary>
/// <inheritdoc />
public partial class _20261220034612_AddWatchdogEventWorkspace : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "workspace_id",
            table: "watchdog_events",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_watchdog_events_workspace_kind",
            table: "watchdog_events",
            columns: new[] { "workspace_id", "kind" });

        // A governor row's detail opens with "conversation <id>" (36-character agent id).
        migrationBuilder.Sql("""
            UPDATE watchdog_events
            SET workspace_id = (
              SELECT a.workspace_id FROM agents a
              WHERE a.id = substr(watchdog_events.detail, 14, 36))
            WHERE workspace_id IS NULL
              AND detail LIKE 'conversation %'
              AND EXISTS (
                SELECT 1 FROM agents a
                WHERE a.id = substr(watchdog_events.detail, 14, 36)
                  AND a.workspace_id IS NOT NULL);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_watchdog_events_workspace_kind",
            table: "watchdog_events");

        migrationBuilder.DropColumn(
            name: "workspace_id",
            table: "watchdog_events");
    }
}
