using System.Globalization;
using CsCheck;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The read-only connection is the enforcement backstop behind the lexical gate:
///     over arbitrary SQL - including the writable-CTE form the gate deliberately does not
///     parse - the database is never changed. A generated table of every SQLite value type
///     reads back through the capped page with each cell mapped to its SelfQueryCell form.</summary>
[Trait("Category", "Property")]
public sealed class SqliteFileAccessPropertyTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-sq-prop").FullName;
  private int _dbCounter;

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

  private static readonly Gen<string> GenText = Gen.String[Gen.Char['a', 'z'], 0, 8];

  private static readonly Gen<object?> GenCell = Gen.OneOf(
      Gen.Const(default(object?)),
      Gen.Long[-1_000_000L, 1_000_000L].Select(v => (object?)v),
      Gen.Double[-1_000.0, 1_000.0].Select(v => (object?)v),
      GenText.Select(s => (object?)s),
      Gen.Byte.Array[0, 8].Select(b => (object?)b));

  private static readonly Gen<(object?[] Values, int Cap)> GenTable =
      from values in GenCell.Array[0, 6]
      from cap in Gen.Int[0, 8]
      select (values, cap);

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

  [Fact]
  public void Query_GeneratedTable_ReturnsTheCappedRowsAndMapsEveryCell()
  {
    SqliteFileAccess access = new();

    GenTable.Sample(sample =>
    {
      string path = Path.Combine(_root, $"cells-{Interlocked.Increment(ref _dbCounter)}.db");
      CreateCells(path);
      InsertRows(path, sample.Values);
      Result<SelfQueryResult> result = access.QueryAsync(
          path, "SELECT v FROM cells ORDER BY rowid", sample.Cap, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

      Assert.True(result.IsSuccess, result.Error?.Message ?? "query failed");
      SelfQueryResult page = result.Value;
      Assert.Equal(["v"], page.Columns);
      Assert.Equal(Math.Min(sample.Values.Length, sample.Cap), page.Rows.Count);
      Assert.Equal(sample.Values.Length > sample.Cap, page.Truncated);
      for (int i = 0; i < page.Rows.Count; i++)
      {
        SelfQueryCell cell = Assert.Single(page.Rows[i]);
        AssertCell(sample.Values[i], cell);
      }
    });
  }

  private static void AssertCell(object? expected, SelfQueryCell actual)
  {
    switch (expected)
    {
      case null:
        Assert.Equal(SelfQueryCell.Null, actual);
        break;
      case byte[] blob:
        Assert.Null(actual.Text);
        Assert.Equal(blob.Length, actual.BlobByteCount);
        break;
      case string text:
        Assert.Equal(text, actual.Text);
        Assert.Null(actual.BlobByteCount);
        break;
      case long integer:
        Assert.Equal(integer, long.Parse(actual.Text!, CultureInfo.InvariantCulture));
        Assert.Null(actual.BlobByteCount);
        break;
      case double real:
        Assert.Equal(real, double.Parse(actual.Text!, CultureInfo.InvariantCulture));
        Assert.Null(actual.BlobByteCount);
        break;
      default:
        Assert.Fail("generated a cell type the table does not hold");
        break;
    }
  }

  private static void CreateCells(string path)
  {
    using SqliteConnection connection = new($"Data Source={path}");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "CREATE TABLE cells (v);";
    _ = command.ExecuteNonQuery();
  }

  private static void InsertRows(string path, object?[] values)
  {
    using SqliteConnection connection = new($"Data Source={path}");
    connection.Open();
    using SqliteCommand insert = connection.CreateCommand();
    insert.CommandText = "INSERT INTO cells (v) VALUES ($v);";
    SqliteParameter parameter = insert.CreateParameter();
    parameter.ParameterName = "$v";
    _ = insert.Parameters.Add(parameter);
    foreach (object? value in values)
    {
      parameter.Value = value ?? DBNull.Value;
      _ = insert.ExecuteNonQuery();
    }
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
