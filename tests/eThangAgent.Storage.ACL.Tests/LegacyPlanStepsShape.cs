using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>Restores the pre-V24 plan tables on a database a migration test is about to rewind.
///     <para>WHY THIS EXISTS: the migration tests seed a fully-migrated database and then stamp
///     an older <c>user_version</c> so the constructor re-runs the migrations above it. That is
///     only faithful if the tables below the stamp really are the OLD shape. Two migrations
///     reshape the plan tables - V24 (issue #310) drops <c>todo_id</c>, and V50 drops both
///     tables entirely - so a current-shaped database no longer resembles what a V14 or V19
///     database carried. V20's rebuild copies <c>todo_id</c> and V49 alters both tables, so a
///     fixture missing them fails on the fixture rather than on any real database (measured:
///     'no such table: plans', then 'no such table: plan_steps').</para>
///     <para>THE SHAPES ARE THE V13 ONES VERBATIM, with V24's removal undone, and no CHECK
///     constraints: V20 rebuilds the tables with its own, so restoring them here would hide a
///     regression in that rebuild.</para>
///     <para>BOTH TABLES ARE RESTORED TOGETHER. A child without its parent is not a shape any
///     database ever had.</para></summary>
internal static class LegacyPlanStepsShape
{
  /// <summary>Re-adds <c>plans</c> and the pre-V24 <c>plan_steps</c> (with <c>todo_id</c>).
  ///     Call it before stamping a <c>user_version</c> below 24.</summary>
  public static void Restore(SqliteConnection connection)
  {
    ArgumentNullException.ThrowIfNull(connection);
    // Named decision (CA2100): the SQL is a literal fixture, never user input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    using SqliteCommand command = connection.CreateCommand();
    // A database at the current version has neither table (V50 removed them), so the shape is
    // created outright; one that still carries plan_steps in its post-V24 shape is rebuilt.
    command.CommandText = """
        CREATE TABLE IF NOT EXISTS plans (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id TEXT NOT NULL,
            session_id TEXT NOT NULL,
            title TEXT NOT NULL,
            goal TEXT NOT NULL,
            status TEXT NOT NULL,
            version INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS plan_steps (
            plan_id INTEGER NOT NULL REFERENCES plans(id),
            position INTEGER NOT NULL,
            title TEXT NOT NULL,
            detail TEXT,
            todo_id INTEGER,
            status TEXT NOT NULL,
            PRIMARY KEY (plan_id, position)
        );
        """;
    _ = command.ExecuteNonQuery();
#pragma warning restore CA2100

    if (HasColumn(connection, "plan_steps", "todo_id"))
    {
      return;
    }

    // Named decision (CA2100): the SQL is a literal fixture, never user input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    using SqliteCommand rebuild = connection.CreateCommand();
    rebuild.CommandText = """
        CREATE TABLE plan_steps_pre_v24 (
            plan_id INTEGER NOT NULL REFERENCES plans(id),
            position INTEGER NOT NULL,
            title TEXT NOT NULL,
            detail TEXT,
            todo_id INTEGER,
            status TEXT NOT NULL,
            PRIMARY KEY (plan_id, position)
        );
        INSERT INTO plan_steps_pre_v24 (plan_id, position, title, detail, todo_id, status)
            SELECT plan_id, position, title, detail, NULL, status FROM plan_steps;
        DROP TABLE plan_steps;
        ALTER TABLE plan_steps_pre_v24 RENAME TO plan_steps;
        """;
    _ = rebuild.ExecuteNonQuery();
#pragma warning restore CA2100
  }

  private static bool HasColumn(SqliteConnection connection, string table, string column)
  {
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the table is a literal from this file and the column arrives as
    // a parameter to pragma_table_info.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = "SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name = @column;";
#pragma warning restore CA2100
    _ = command.Parameters.AddWithValue("@table", table);
    _ = command.Parameters.AddWithValue("@column", column);
    return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
  }
}
