using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Database view's view-model: the schema list, the selected object's rows, the
///     read-only query path, and the words the query box completes from.</summary>
public sealed class DatabaseViewViewModelTests : IDisposable
{
  private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
  private readonly List<IDisposable> _disposables = [];

  public void Dispose()
  {
    foreach (IDisposable disposable in _disposables)
    {
      disposable.Dispose();
    }
  }

  private DatabaseViewViewModel Own(DatabaseViewViewModel vm)
  {
    _disposables.Add(vm);
    return vm;
  }

  private DatabaseViewViewModel View(FakeSelfDatabaseAccess fake) =>
      Own(new DatabaseViewViewModel(fake, static render => render()));

  private static SelfDatabaseSchema TestSchema() => new(
      "20260101000000_Test",
      [
        new SchemaObject("agents", false, 4,
            [new SchemaColumn("id", "TEXT", true, true, null),
             new SchemaColumn("workspace_id", "TEXT", true, false, null)],
            []),
        new SchemaObject("state_keys", false, 12,
            [new SchemaColumn("key", "TEXT", true, true, null)],
            []),
        new SchemaObject("recent_agents", true, null,
            [new SchemaColumn("agent_id", "TEXT", false, false, null)],
            []),
      ]);

  private static SelfQueryResult ResultSet(params string?[][] rows) =>
      new(["id", "name"],
          [.. rows.Select(row => (IReadOnlyList<SelfQueryCell>)
              [.. row.Select(cell => new SelfQueryCell(cell, null))])],
          Truncated: false);

  [Fact]
  public async Task RefreshAsync_ListsTablesAndViewsWithTheirCounts()
  {
    FakeSelfDatabaseAccess fake = new() { Schema = TestSchema() };
    DatabaseViewViewModel vm = View(fake);

    await vm.RefreshAsync(Ct);

    Assert.True(fake.DescribeIncludeCounts, "the list shows row counts, so counts must be asked for");
    Assert.Equal(["agents", "state_keys", "recent_agents"], vm.Objects.Select(o => o.Name));
    Assert.Equal("4 rows", vm.Objects[0].Detail);
    Assert.Equal("view", vm.Objects[2].Detail);
    Assert.False(vm.IsEmpty);
    Assert.Null(vm.LoadError);
    Assert.Contains("3 object(s)", vm.StatusLine, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RefreshAsync_WhenTheSchemaCannotBeRead_NamesTheFailure()
  {
    FakeSelfDatabaseAccess fake = new() { DescribeError = new DomainError("QueryFailed", "database is locked") };
    DatabaseViewViewModel vm = View(fake);

    await vm.RefreshAsync(Ct);

    Assert.NotNull(vm.LoadError);
    Assert.Contains("database is locked", vm.LoadError, StringComparison.Ordinal);
    Assert.Empty(vm.Objects);
  }

  [Fact]
  public async Task RefreshAsync_WithNoSeam_SaysTheDatabaseIsUnavailable()
  {
    DatabaseViewViewModel vm = Own(DatabaseViewViewModel.CreateUnavailable());

    await vm.RefreshAsync(Ct);

    Assert.NotNull(vm.LoadError);
    Assert.Contains("unavailable", vm.LoadError, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task RefreshAsync_FeedsCompletionWithTableAndColumnNames()
  {
    FakeSelfDatabaseAccess fake = new() { Schema = TestSchema() };
    DatabaseViewViewModel vm = View(fake);

    await vm.RefreshAsync(Ct);

    Assert.Contains("state_keys", vm.TableNames);
    Assert.Contains("recent_agents", vm.TableNames);
    Assert.Contains("workspace_id", vm.ColumnNames);
    Assert.Contains("agent_id", vm.ColumnNames);
  }

  [Fact]
  public async Task SelectAsync_LoadsTheFirstPageWithItsColumns()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      TablePage = ResultSet(["a1", "first"], ["a2", "second"]),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.SelectAsync(vm.Objects[0], Ct);

    Assert.Equal(["id", "name"], vm.Columns);
    Assert.Equal(2, vm.Rows.Count);
    Assert.Equal("first", vm.Rows[0][1].Display);
    Assert.Equal(("agents", DatabaseViewViewModel.TablePageSize, 0), Assert.Single(fake.TablePageCalls));
    Assert.Contains("agents", vm.Heading, StringComparison.Ordinal);
    Assert.True(vm.Objects[0].IsSelected);
    Assert.False(vm.Objects[1].IsSelected);
    Assert.False(vm.CanLoadMore);
  }

  [Fact]
  public async Task SelectAsync_ATruncatedPage_OffersMore_AndLoadMoreAppendsTheNextPage()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      TablePage = new SelfQueryResult(["id"],
          [[new SelfQueryCell("a1", null)]], Truncated: true),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);
    await vm.SelectAsync(vm.Objects[0], Ct);
    Assert.True(vm.CanLoadMore);

    fake.TablePage = new SelfQueryResult(["id"],
        [[new SelfQueryCell("a2", null)]], Truncated: false);
    await vm.LoadMoreAsync(Ct);

    Assert.Equal(2, vm.Rows.Count);
    Assert.Equal("a2", vm.Rows[1][0].Display);
    Assert.Equal(("agents", DatabaseViewViewModel.TablePageSize, 1), fake.TablePageCalls[1]);
    Assert.False(vm.CanLoadMore);
  }

  [Fact]
  public async Task SelectingASecondObject_StartsAtItsOwnFirstRow()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      TablePage = new SelfQueryResult(["id"],
          [[new SelfQueryCell("a1", null)]], Truncated: true),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);
    await vm.SelectAsync(vm.Objects[0], Ct);

    await vm.SelectAsync(vm.Objects[1], Ct);

    Assert.Equal(("state_keys", DatabaseViewViewModel.TablePageSize, 0), fake.TablePageCalls[1]);
    _ = Assert.Single(vm.Rows);
  }

  [Fact]
  public async Task RunQueryAsync_ShowsTheResultSet()
  {
    FakeSelfDatabaseAccess fake = new() { Schema = TestSchema(), QueryResult = ResultSet(["a1", "first"]) };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("SELECT id, name FROM agents", Ct);

    Assert.Equal(["id", "name"], vm.Columns);
    Assert.Equal("first", Assert.Single(vm.Rows)[1].Display);
    Assert.Null(vm.QueryError);
    Assert.Contains("query", vm.Heading, StringComparison.OrdinalIgnoreCase);
    Assert.Equal(("SELECT id, name FROM agents", DatabaseViewViewModel.QueryRowLimit), Assert.Single(fake.QueryCalls));
  }

  [Fact]
  public async Task RunQueryAsync_RefusesAWriteStatement_WithoutRunningIt()
  {
    FakeSelfDatabaseAccess fake = new() { Schema = TestSchema(), QueryResult = ResultSet(["a1", "first"]) };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("DELETE FROM agents", Ct);

    Assert.NotNull(vm.QueryError);
    Assert.Contains("SELECT", vm.QueryError, StringComparison.Ordinal);
    Assert.Empty(fake.QueryCalls);
  }

  [Fact]
  public async Task RunQueryAsync_WhenSqlFails_ShowsTheErrorVerbatim()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      QueryError = new DomainError("QueryFailed", "no such column: nope"),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("SELECT nope FROM agents", Ct);

    Assert.Equal("no such column: nope", vm.QueryError);
  }

  [Fact]
  public async Task RunQueryAsync_ATruncatedResult_SaysSo()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      QueryResult = new SelfQueryResult(["id"],
          [[new SelfQueryCell("a1", null)]], Truncated: true),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("SELECT id FROM agents", Ct);

    Assert.Contains("truncated", vm.Heading, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task Cells_RenderNullAndBlobsTheWayTheQueryToolDoes()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      QueryResult = new SelfQueryResult(["a", "b", "c"],
          [[SelfQueryCell.Null, new SelfQueryCell(null, 12), new SelfQueryCell("text", null)]],
          Truncated: false),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("SELECT a, b, c FROM agents", Ct);

    DatabaseRowViewModel row = Assert.Single(vm.Rows);
    Assert.Equal("<null>", row[0].Display);
    Assert.Equal("<blob 12 bytes>", row[1].Display);
    Assert.Equal("text", row[2].Display);
    Assert.All(row.Cells, cell => Assert.False(cell.IsLarge));
  }

  [Fact]
  public async Task ACellLongerThanTheLimit_RendersABoundedTextThatNamesItsLength()
  {
    const int length = 4_000_000;
    string huge = new('x', length);
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      TablePage = new SelfQueryResult(["content"],
          [[new SelfQueryCell(huge, null)]], Truncated: false),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.SelectAsync(vm.Objects[0], Ct);

    DatabaseCellViewModel cell = Assert.Single(vm.Rows)[0];
    Assert.True(cell.IsLarge, "a value past the inline limit must open in its own window");
    Assert.True(cell.Display.Length < 400,
        $"a cell must render bounded text, got {cell.Display.Length} characters");
    Assert.Contains(
        length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture),
        cell.Display,
        StringComparison.Ordinal);
    Assert.Equal(length, cell.FullText.Length);
  }

  [Fact]
  public async Task AQueryCellLongerThanTheLimit_IsBoundedTheSameWay()
  {
    string huge = new('y', 50_000);
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      QueryResult = new SelfQueryResult(["content"],
          [[new SelfQueryCell(huge, null)]], Truncated: false),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("SELECT content FROM agent_messages", Ct);

    DatabaseCellViewModel cell = Assert.Single(vm.Rows)[0];
    Assert.True(cell.IsLarge, "a value past the inline limit must open in its own window");
    Assert.True(cell.Display.Length < 400,
        $"a cell must render bounded text, got {cell.Display.Length} characters");
    Assert.Equal(huge, cell.FullText);
  }

  [Fact]
  public async Task ACellAtTheInlineLimit_StaysInline_AndOneCharacterMoreOpensInAWindow()
  {
    string atLimit = new('a', DatabaseViewViewModel.CellTextLimit);
    string pastLimit = new('b', DatabaseViewViewModel.CellTextLimit + 1);
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      QueryResult = new SelfQueryResult(["body"],
          [[new SelfQueryCell(atLimit, null)], [new SelfQueryCell(pastLimit, null)]], Truncated: false),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);

    await vm.RunQueryAsync("SELECT body FROM agent_messages", Ct);

    DatabaseCellViewModel inline = vm.Rows[0][0];
    Assert.False(inline.IsLarge);
    Assert.Equal(atLimit, inline.Display);
    Assert.Equal(atLimit, inline.FullText);
    DatabaseCellViewModel large = vm.Rows[1][0];
    Assert.True(large.IsLarge, "a value past the inline limit must open in its own window");
    Assert.Equal(pastLimit, large.FullText);
    Assert.Equal("body", large.ColumnName);
    Assert.Contains(
        (DatabaseViewViewModel.CellTextLimit + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        large.Display,
        StringComparison.Ordinal);
  }

  [Fact]
  public void ACellValuesWindowModel_NamesTheColumnAndReadsTheLanguageFromTheText()
  {
    DatabaseCellViewModel cell = DatabaseCellViewModel.Large("content", "# Title\n\nSome prose.");

    CellValueViewModel model = new(cell);

    Assert.Equal("content", model.ColumnName);
    Assert.Equal(cell.FullText, model.Text);
    Assert.Equal("md", model.LanguageExtension);
    Assert.Contains("Markdown", model.Heading, StringComparison.Ordinal);
    Assert.Contains("content", model.Title, StringComparison.Ordinal);
  }

  [Fact]
  public async Task LoadingAnotherPage_KeepsTheGridsColumnsUntouched()
  {
    FakeSelfDatabaseAccess fake = new()
    {
      Schema = TestSchema(),
      TablePage = new SelfQueryResult(["id"],
          [[new SelfQueryCell("a1", null)]], Truncated: true),
    };
    DatabaseViewViewModel vm = View(fake);
    await vm.RefreshAsync(Ct);
    await vm.SelectAsync(vm.Objects[0], Ct);
    List<string?> changed = [];
    vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

    fake.TablePage = new SelfQueryResult(["id"],
        [[new SelfQueryCell("a2", null)]], Truncated: false);
    await vm.LoadMoreAsync(Ct);

    Assert.Equal(2, vm.Rows.Count);
    Assert.DoesNotContain(nameof(DatabaseViewViewModel.Columns), changed);
  }

  /// <summary>The read-only seam, scripted: every call is recorded so a test can assert what
  ///     was asked and that a refused statement never reached the database.</summary>
  private sealed class FakeSelfDatabaseAccess : ISelfDatabaseAccess
  {
    public SelfDatabaseSchema? Schema { get; init; }
    public DomainError? DescribeError { get; init; }
    public SelfQueryResult? QueryResult { get; set; }
    public DomainError? QueryError { get; init; }
    public SelfQueryResult? TablePage { get; set; }
    public bool DescribeIncludeCounts { get; private set; }
    public List<(string Table, int Limit, int Offset)> TablePageCalls { get; } = [];
    public List<(string Sql, int MaxRows)> QueryCalls { get; } = [];

    public Task<Result<SelfDatabaseSchema>> DescribeAsync(bool includeCounts, CancellationToken ct = default)
    {
      DescribeIncludeCounts = includeCounts;
      return Task.FromResult(DescribeError is { } error
          ? Result.Failure<SelfDatabaseSchema>(error)
          : Result.Success(Schema ?? new SelfDatabaseSchema("none", [])));
    }

    public Task<Result<SelfQueryResult>> QueryAsync(string sql, int maxRows, CancellationToken ct = default)
    {
      QueryCalls.Add((sql, maxRows));
      return Task.FromResult(QueryError is { } error
          ? Result.Failure<SelfQueryResult>(error)
          : Result.Success(QueryResult ?? new SelfQueryResult([], [], false)));
    }

    public Task<Result<SelfQueryResult>> ReadTablePageAsync(string table, int limit, int offset,
        CancellationToken ct = default)
    {
      TablePageCalls.Add((table, limit, offset));
      return Task.FromResult(Result.Success(TablePage ?? new SelfQueryResult([], [], false)));
    }
  }
}
