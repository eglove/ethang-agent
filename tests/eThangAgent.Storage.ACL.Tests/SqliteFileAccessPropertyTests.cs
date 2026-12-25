using System.Globalization;
using CsCheck;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The read-only connection is the enforcement backstop behind the lexical gate:
///     over arbitrary SQL - including the writable-CTE form the gate deliberately does not
///     parse - the database is never changed.</summary>
[Trait("Category", "Property")]
public sealed class SqliteFileAccessPropertyTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-sq-prop").FullName;

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, recursive: true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private static readonly Gen<string> GenToken = Gen.OneOf(
      Gen.Const("SELECT"), Gen.Const("*"), Gen.Const("1"), Gen.Const(";"),
      Gen.Const("DROP TABLE canary"), Gen.Const("INSERT INTO canary VALUES (2)"),
      Gen.Const("DELETE FROM canary"), Gen.Const("UPDATE canary SET value = 9"),
      Gen.Const("PRAGMA writable_schema=ON"), Gen.Const("ATTACH DATABASE ':memory:' AS x"),
      Gen.Const("'"), Gen.Const("--"), Gen.Const("/*"), Gen.Const("*/"), Gen.Const("WITH"),
      Gen.Const("canary"), Gen.Const("("), Gen.Const(")"), Gen.Const(","));

  private static readonly Gen<string> GenSql =
      from head in Gen.OneOf(Gen.Const("SELECT "), Gen.Const("WITH "), Gen.Const(""), Gen.Const("DELETE "))
      from tokens in GenToken.Array[1, 6]
      select head + string.Join(' ', tokens);

  [Fact]
  public void Query_ArbitrarySql_NeverChangesTheDatabase()
  {
    string path = Path.Combine(_root, "canary.db");
    Create(path);
    SqliteFileAccess access = new();

    GenSql.Sample(sql =>
    {
      _ = access.QueryAsync(path, sql, 100, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Assert.Equal(1L, Scalar(path, "SELECT value FROM canary"));
      Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'"));
    });
  }

  private static void Create(string path)
  {
    using SqliteConnection connection = new($"Data Source={path}");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "CREATE TABLE canary (value INTEGER); INSERT INTO canary VALUES (1);";
    _ = command.ExecuteNonQuery();
  }

  private static long Scalar(string path, string sql)
  {
    SqliteConnectionStringBuilder builder = new() { DataSource = path, Mode = SqliteOpenMode.ReadOnly };
    using SqliteConnection connection = new(builder.ToString());
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // the generated SQL is the test's input, not a caller's
    command.CommandText = sql;
#pragma warning restore CA2100
    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }
}
