using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <summary>Adds the session title column and fills it for every session already stored,
///     from the first user message of that session's transcript: the first line of the
///     text, trimmed, cut to 60 characters with an ellipsis when it was longer.</summary>
public partial class _20261215004448_AddAgentTitle : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "title",
            table: "agents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE agents
            SET title = (
              SELECT CASE
                  WHEN instr(trim(m.content, ' ' || char(10) || char(13)), char(10)) > 0
                    THEN substr(trim(m.content, ' ' || char(10) || char(13)), 1,
                                instr(trim(m.content, ' ' || char(10) || char(13)), char(10)) - 1)
                  ELSE trim(m.content, ' ' || char(10) || char(13))
                END
              FROM agent_messages m
              WHERE m.agent_id = agents.id AND m.role = 'User'
              ORDER BY m.seq
              LIMIT 1)
            WHERE title IS NULL;
            """);

        migrationBuilder.Sql("""
            UPDATE agents
            SET title = substr(title, 1, 60) || '…'
            WHERE title IS NOT NULL AND length(title) > 60;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "title",
            table: "agents");
    }
}
