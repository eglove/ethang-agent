using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One object in the Database view's list: a table or a view, with its row count when
///     the schema read carried one.</summary>
internal sealed partial class DatabaseObjectRowViewModel(string name, bool isView, long? rowCount)
    : ObservableObject
{
  /// <summary>The object's name as sqlite_master spells it.</summary>
  public string Name { get; } = name;

  /// <summary>True for a view, false for a table.</summary>
  public bool IsView { get; } = isView;

  /// <summary>The row count, or null when it was not taken.</summary>
  public long? RowCount { get; } = rowCount;

  /// <summary>The line under the name: the row count, or the word 'view'.</summary>
  public string Detail => (IsView, RowCount) switch
  {
    (true, _) => "view",
    (false, { } count) => string.Create(CultureInfo.InvariantCulture, $"{count} rows"),
    _ => string.Empty,
  };

  /// <summary>True for the object the grid is showing.</summary>
  [ObservableProperty]
  public partial bool IsSelected { get; set; }
}

/// <summary>One cell of the grid: a value within <see cref="DatabaseViewViewModel.CellTextLimit"/> characters
///     renders inline; a longer one renders as a button whose label names the value's length
///     and which carries the whole value to the window that shows it.</summary>
internal sealed class DatabaseCellViewModel
{
  private DatabaseCellViewModel(string columnName, string display, bool isLarge, string fullText)
  {
    ColumnName = columnName;
    Display = display;
    IsLarge = isLarge;
    FullText = fullText;
  }

  /// <summary>The column the cell belongs to, as the result named it.</summary>
  public string ColumnName { get; }

  /// <summary>The text the grid shows: the value itself, or the button's label.</summary>
  public string Display { get; }

  /// <summary>True when the value is too long to show inline and opens in its own window.
  ///     </summary>
  public bool IsLarge { get; }

  /// <summary>The whole value, which is what the window shows.</summary>
  public string FullText { get; }

  /// <summary>A cell whose value is shown inline.</summary>
  /// <param name="columnName">The column the cell belongs to.</param>
  /// <param name="text">The text the cell shows.</param>
  public static DatabaseCellViewModel Inline(string columnName, string text) =>
      new(columnName, text, isLarge: false, text);

  /// <summary>A cell whose value is too long to show inline.</summary>
  /// <param name="columnName">The column the cell belongs to.</param>
  /// <param name="text">The whole value.</param>
  public static DatabaseCellViewModel Large(string columnName, string text) =>
      new(columnName,
          string.Create(CultureInfo.InvariantCulture, $"Show {text.Length:N0} chars"),
          isLarge: true,
          text);
}

/// <summary>One row of the grid: its cells in column order, addressed by column index so a
///     grid column binds to <c>[i]</c> without the row knowing the column's name.</summary>
/// <param name="cells">The cells, one entry per column.</param>
internal sealed class DatabaseRowViewModel(IReadOnlyList<DatabaseCellViewModel> cells)
{
  /// <summary>The cells, one entry per column.</summary>
  public IReadOnlyList<DatabaseCellViewModel> Cells { get; } = cells;

  /// <summary>The cell at a column index.</summary>
  /// <param name="index">The column's position in the result.</param>
  public DatabaseCellViewModel this[int index] => Cells[index];
}

/// <summary>The workbench's Database view: a read-only viewer over the app's own SQLite
///     database — the object list on the left, the selected object's rows or a query's result
///     on the right, and a read-only SQL box above them.
///     <para>READ-ONLY BY CONSTRUCTION: every read goes through <see cref="ISelfDatabaseAccess"/>,
///     which runs on a read-only connection, and a query must pass
///     <see cref="ReadOnlySqlValidator"/> before it is sent. The view has no writer to
///     offer.</para>
///     <para>NO POLLING: the database is written constantly by sessions, and a grid that
///     reloads under a reader is worse than one that waits to be asked. The schema loads when
///     the view is opened and on an explicit refresh.</para></summary>
internal sealed partial class DatabaseViewViewModel(ISelfDatabaseAccess? database, Action<Action> marshal)
    : ObservableObject, IDisposable
{
  /// <summary>The rows one table page reads.</summary>
  public const int TablePageSize = 200;

  /// <summary>The row cap one query result is read with.</summary>
  public const int QueryRowLimit = 500;

  /// <summary>The most characters one cell shows inline. A longer value renders as a button
  ///     naming its length that opens the whole value in its own window.</summary>
  public const int CellTextLimit = 200;

  private readonly ISelfDatabaseAccess? _database = database;
  private readonly Action<Action> _marshal = marshal ?? throw new ArgumentNullException(nameof(marshal));

  private string? _openName;
  private bool _started;
  private bool _disposed;

  /// <summary>A view with no seam: renders its unavailable state rather than a blank pane.
  ///     A method, not a shared instance, because the view is disposed with the rail that owns
  ///     it.</summary>
  public static DatabaseViewViewModel CreateUnavailable() =>
      new(database: null, static render => render());

  /// <summary>Every table and view the schema reports, in the order reported.</summary>
  public ObservableCollection<DatabaseObjectRowViewModel> Objects { get; } = [];

  /// <summary>The grid's rows: the selected object's page, or the last query's result.</summary>
  public ObservableCollection<DatabaseRowViewModel> Rows { get; } = [];

  /// <summary>Every table and view name, for the query box's completion.</summary>
  public IReadOnlyList<string> TableNames { get; private set; } = [];

  /// <summary>Every column name in the database, for the query box's completion.</summary>
  public IReadOnlyList<string> ColumnNames { get; private set; } = [];

  /// <summary>The header's right-hand status: the object counts, or the load failure.</summary>
  [ObservableProperty]
  public partial string StatusLine { get; private set; } = "live";

  /// <summary>Non-null when the schema could not be read; renders instead of the empty state.
  ///     A storage failure is not 'no tables' - the two must never look the same.</summary>
  [ObservableProperty]
  public partial string? LoadError { get; private set; }

  /// <summary>True when the database holds no objects and there is no failure to report.
  ///     </summary>
  [ObservableProperty]
  public partial bool IsEmpty { get; private set; } = true;

  /// <summary>What the grid is showing, in one line: the object and its row count, or the
  ///     query result's shape and truncation.</summary>
  [ObservableProperty]
  public partial string Heading { get; private set; } = string.Empty;

  /// <summary>The last query's failure, verbatim, or null when it ran. A SQL error is the
  ///     reader's to correct, so it is shown as the engine wrote it.</summary>
  [ObservableProperty]
  public partial string? QueryError { get; private set; }

  /// <summary>The result's column names, in order. The view rebuilds the grid's columns when
  ///     this changes.</summary>
  [ObservableProperty]
  public partial IReadOnlyList<string> Columns { get; private set; } = [];

  /// <summary>True when a result is displayed, so the grid replaces the hint.</summary>
  [ObservableProperty]
  public partial bool HasResult { get; private set; }

  /// <summary>True when the selected object has more rows than the page shown.</summary>
  [ObservableProperty]
  public partial bool CanLoadMore { get; private set; }

  /// <summary>Marks the view started. Idempotent; the view reads nothing until asked.
  ///     </summary>
  public void Start()
  {
    if (_disposed || _started)
    {
      return;
    }

    _started = true;
  }

  /// <summary>Re-reads the schema and the object list, keeping the open object open.
  ///     </summary>
  /// <param name="ct">Cancellation.</param>
  public async Task RefreshAsync(CancellationToken ct)
  {
    if (_disposed)
    {
      return;
    }

    if (_database is null)
    {
      Apply(() =>
      {
        LoadError = "The database is unavailable in this host.";
        StatusLine = "unavailable";
      });
      return;
    }

    Result<SelfDatabaseSchema> described = await _database.DescribeAsync(includeCounts: true, ct)
        .ConfigureAwait(false);
    if (!described.IsSuccess)
    {
      Apply(() =>
      {
        LoadError = $"database unavailable: {described.Error.Message}";
        StatusLine = "error";
      });
      return;
    }

    SelfDatabaseSchema schema = described.Value;
    List<DatabaseObjectRowViewModel> objects =
        [.. schema.Objects.Select(o => new DatabaseObjectRowViewModel(o.Name, o.IsView, o.RowCount))];
    int tables = schema.Objects.Count(o => !o.IsView);
    int views = schema.Objects.Count(o => o.IsView);
    Apply(() =>
    {
      LoadError = null;
      StatusLine = string.Create(CultureInfo.InvariantCulture,
          $"live \u00B7 {schema.Objects.Count} object(s) \u00B7 {tables} table(s), {views} view(s)");
      TableNames = [.. schema.Objects.Select(o => o.Name)];
      ColumnNames = [.. schema.Objects
          .SelectMany(o => o.Columns)
          .Select(column => column.Name)
          .Distinct(StringComparer.Ordinal)];
      Objects.Clear();
      foreach (DatabaseObjectRowViewModel row in objects)
      {
        row.IsSelected = string.Equals(row.Name, _openName, StringComparison.Ordinal);
        Objects.Add(row);
      }

      IsEmpty = Objects.Count == 0;
    });
  }

  /// <summary>Opens one object: its first page of rows and its columns.</summary>
  /// <param name="row">The object to open.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task SelectAsync(DatabaseObjectRowViewModel row, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(row);
    if (_disposed || _database is null)
    {
      return;
    }

    _openName = row.Name;
    Apply(() =>
    {
      foreach (DatabaseObjectRowViewModel item in Objects)
      {
        item.IsSelected = ReferenceEquals(item, row);
      }

      QueryError = null;
    });
    await LoadPageAsync(row.Name, offset: 0, ct).ConfigureAwait(false);
  }

  /// <summary>Appends the next page of the open object's rows.</summary>
  /// <param name="ct">Cancellation.</param>
  public async Task LoadMoreAsync(CancellationToken ct = default)
  {
    if (_disposed || _database is null || _openName is not { } name || !CanLoadMore)
    {
      return;
    }

    await LoadPageAsync(name, Rows.Count, ct).ConfigureAwait(false);
  }

  /// <summary>Runs one read-only query and shows its result. A statement that is not a single
  ///     SELECT or WITH is refused before it reaches the database.</summary>
  /// <param name="sql">The statement the reader wrote.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task RunQueryAsync(string sql, CancellationToken ct = default)
  {
    if (_disposed || _database is null)
    {
      return;
    }

    DomainError? invalid = ReadOnlySqlValidator.Validate(sql);
    if (invalid is not null)
    {
      Apply(() => QueryError = invalid.Message);
      return;
    }

    Result<SelfQueryResult> queried = await _database.QueryAsync(sql, QueryRowLimit, ct)
        .ConfigureAwait(false);
    if (!queried.IsSuccess)
    {
      Apply(() => QueryError = queried.Error.Message);
      return;
    }

    SelfQueryResult result = queried.Value;
    Apply(() =>
    {
      QueryError = null;
      _openName = null;
      foreach (DatabaseObjectRowViewModel item in Objects)
      {
        item.IsSelected = false;
      }

      PublishColumns(result.Columns);
      HasResult = result.Columns.Count > 0;
      Rows.Clear();
      foreach (IReadOnlyList<SelfQueryCell> row in result.Rows)
      {
        Rows.Add(new DatabaseRowViewModel([.. row.Select((cell, i) => Cell(ColumnAt(result.Columns, i), cell))]));
      }

      CanLoadMore = false;
      string truncated = result.Truncated
          ? string.Create(CultureInfo.InvariantCulture, $" \u00B7 truncated at {QueryRowLimit} rows")
          : string.Empty;
      Heading = string.Create(CultureInfo.InvariantCulture,
          $"query result \u00B7 {result.Rows.Count} row(s), {result.Columns.Count} column(s){truncated}");
    });
  }

  /// <summary>Reads one page of an object's rows at <paramref name="offset"/> and appends it,
  ///     replacing whatever the grid held when the offset is zero.</summary>
  private async Task LoadPageAsync(string table, int offset, CancellationToken ct)
  {
    if (_database is null)
    {
      return;
    }

    Result<SelfQueryResult> page = await _database
        .ReadTablePageAsync(table, TablePageSize, offset, ct).ConfigureAwait(false);
    if (!page.IsSuccess)
    {
      Apply(() => QueryError = page.Error.Message);
      return;
    }

    SelfQueryResult result = page.Value;
    Apply(() =>
    {
      QueryError = null;
      PublishColumns(result.Columns);
      HasResult = result.Columns.Count > 0;
      if (offset == 0)
      {
        Rows.Clear();
      }

      foreach (IReadOnlyList<SelfQueryCell> row in result.Rows)
      {
        Rows.Add(new DatabaseRowViewModel([.. row.Select((cell, i) => Cell(ColumnAt(result.Columns, i), cell))]));
      }

      CanLoadMore = result.Truncated;
      string more = result.Truncated ? " \u00B7 more rows exist" : string.Empty;
      Heading = string.Create(CultureInfo.InvariantCulture,
          $"{table} \u00B7 {Rows.Count} row(s) shown{more}");
    });
  }

  /// <summary>The column name at a position in the result, or the empty string when the row
  ///     carries more cells than the result named columns.</summary>
  private static string ColumnAt(IReadOnlyList<string> columns, int index) =>
      index < columns.Count ? columns[index] : string.Empty;

  /// <summary>The cell one value renders as: NULL and BLOB render the way the query tool
  ///     renders them, so the grid and the tool never disagree about what a cell holds. Text
  ///     longer than <see cref="CellTextLimit"/> characters becomes a button that opens the
  ///     whole value, because a cut value is the one worth reading.</summary>
  private static DatabaseCellViewModel Cell(string columnName, SelfQueryCell cell)
  {
    if (cell.BlobByteCount is { } bytes)
    {
      return DatabaseCellViewModel.Inline(
          columnName, string.Create(CultureInfo.InvariantCulture, $"<blob {bytes} bytes>"));
    }

    string text = cell.Text ?? "<null>";
    return text.Length <= CellTextLimit
        ? DatabaseCellViewModel.Inline(columnName, text)
        : DatabaseCellViewModel.Large(columnName, text);
  }

  /// <summary>Publishes a result's column names, raising the change only when the shape
  ///     differs from the one the grid already holds.</summary>
  private void PublishColumns(IReadOnlyList<string> columns)
  {
    if (!Columns.SequenceEqual(columns, StringComparer.Ordinal))
    {
      Columns = columns;
    }
  }

  /// <summary>Applies a render on the UI thread the view was given.</summary>
  private void Apply(Action render)
  {
    if (_disposed)
    {
      return;
    }

    _marshal(render);
  }

  public void Dispose() => _disposed = true;
}
