using eThangAgent.Storage.ACL.Ef;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The plan-mode removal: the plan_mode column on agents is gone. A fresh database
///     never has it, and a database at the AddPlanMode migration upgrades in place - losing the
///     column, keeping every row, and leaving no migration pending. The table rebuild the drop
///     performs keeps the attempts default (0), so a row inserted without attempts still lands.</summary>
public sealed class DropPlanModeMigrationTests : IDisposable
{
  /// <summary>The schema version immediately BEFORE the drop migration. A literal, because the
  ///     migration before a given one is a fact about THAT migration.</summary>
  private const string AddPlanModeMigrationId = "20261229140417_AddPlanMode";

  private readonly string _dbPath = TemplateDatabase.Copy();

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch { }
#pragma warning restore CA1031, S108
  }

  [Fact]
  public void FreshDatabase_HasNoPlanModeColumn_AndKeepsTheAttemptsDefault()
  {
    _ = new AppDatabase(_dbPath);

    Assert.Equal(0L, Scalar<long>(
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name='plan_mode';"));
    Assert.Equal("0", Scalar<string>(
        "SELECT dflt_value FROM pragma_table_info('agents') WHERE name='attempts';"));
  }

  [Fact]
  public void DatabaseAtAddPlanMode_UpgradesInPlace_DroppingTheColumnAndKeepingTheRow()
  {
    AppDatabase atAddPlanMode = new(_dbPath);
    using (AppDbContext context = atAddPlanMode.CreateDbContext())
    {
      context.GetService<IMigrator>().Migrate(AppDatabase.BaselineMigrationId);
    }

    using (AppDbContext context = atAddPlanMode.CreateDbContext())
    {
      context.GetService<IMigrator>().Migrate(AddPlanModeMigrationId);
    }

    // attempts is stated here: rewinding the fixture through the drop migration's Down rebuilds
    // agents against the older model, which carries no default on that column.
    Execute("INSERT INTO agents (id, status, model_used, task_prompt, created_at, workspace_id, provider, attempts, plan_mode) "
        + "VALUES ('a1', 0, 'm', 'prompt', '2026-12-29T09:00:00.0000000+00:00', 'C:\\ws\\alpha', 'openrouter', 0, 1);");
    Assert.Equal(1L, Scalar<long>("SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name='plan_mode';"));

    AppDatabase upgraded = new(_dbPath);

    Assert.Equal(0L, Scalar<long>(
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name='plan_mode';"));
    Assert.Equal("0", Scalar<string>(
        "SELECT dflt_value FROM pragma_table_info('agents') WHERE name='attempts';"));
    Assert.Equal(1L, Scalar<long>(
        "SELECT COUNT(*) FROM agents WHERE id='a1' AND status = 0 AND model_used = 'm' AND task_prompt = 'prompt' AND workspace_id = 'C:\\ws\\alpha' AND provider = 'openrouter' AND attempts = 0;"));
    using AppDbContext context2 = upgraded.CreateDbContext();
    Assert.Empty(context2.Database.GetPendingMigrations());
  }

  private void Execute(string sql)
  {
    using SqliteConnection connection = new($"Data Source={_dbPath}");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): every caller passes a literal declared in this file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  private T Scalar<T>(string sql)
  {
    using SqliteConnection connection = new($"Data Source={_dbPath}");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    object? value = command.ExecuteScalar();
    Assert.NotNull(value);
    return (T)value;
  }
}
