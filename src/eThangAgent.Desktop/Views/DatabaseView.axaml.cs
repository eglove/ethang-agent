using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workbench's Database pane: the object list, the result grid, and the read-only
///     query box.
///     <para>THE QUERY BOX'S BEHAVIOUR LIVES HERE because each piece is a renderer over the
///     editor rather than a control in the tree: the SQL grammar, the completion window over
///     the keywords and the database's own names, and Enter-to-run.</para>
///     <para>THE GRID'S COLUMNS ARE BUILT FROM THE RESULT, one column per column name,
///     because a result's shape is only known once it arrives. Each cell shows its text
///     inline, or a button that opens the whole value when the value is too long to show.
///     </para>
///     <para>FIRE-AND-FORGET BY DESIGN: a click is a database read, and blocking the handler on
///     it would freeze the shell for the read's duration. The view-model records its own
///     failure in QueryError, so there is no outcome here for a caller to act on.</para>
///     </summary>
internal partial class DatabaseView : UserControl
{
  private readonly TextEditor? _editor;
  private readonly DataGrid? _grid;
  private TextMate.Installation? _highlighting;
  private CompletionWindow? _completion;
  private DatabaseViewViewModel? _bound;

  public DatabaseView()
  {
    InitializeComponent();
    _editor = this.FindControl<TextEditor>("QueryEditor");
    _grid = this.FindControl<DataGrid>("ResultGrid");
    if (_editor is not null)
    {
      EditorPresentation.Apply(_editor);
      _highlighting = ScriptHighlighting.InstallForExtension(_editor, "sql");
      _editor.TextArea.TextEntered += OnQueryTextEntered;
      _editor.TextArea.KeyDown += OnQueryKeyDown;
    }

    DataContextChanged += OnDataContextChanged;
    DetachedFromVisualTree += OnDetachedFromVisualTree;
  }

  private DatabaseViewViewModel? Vm => DataContext as DatabaseViewViewModel;

  /// <summary>Follows the view-model the pane is bound to.</summary>
  private void OnDataContextChanged(object? sender, EventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = DataContext as DatabaseViewViewModel;
    _bound?.PropertyChanged += OnViewModelPropertyChanged;
    RebuildColumns();
  }

  /// <summary>Rebuilds the grid's columns when a result with a new shape arrives.</summary>
  private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(DatabaseViewViewModel.Columns))
    {
      RebuildColumns();
    }
  }

  /// <summary>The widest one column grows, in device-independent pixels. A column sizes to
  ///     its cells, and a cell's text is bounded by
  ///     <see cref="DatabaseViewViewModel.CellTextLimit"/>.</summary>
  private const double MaxColumnWidth = 360;

  /// <summary>Gives the grid one column per result column, each showing the cell at that
  ///     column's position in the row: the text inline, or a button that opens the whole
  ///     value when the cell is too long to show. The column sorts by the cell's whole text.
  ///     </summary>
  private void RebuildColumns()
  {
    if (_grid is null || _bound is null)
    {
      return;
    }

    _grid.Columns.Clear();
    IReadOnlyList<string> columns = _bound.Columns;
    for (int i = 0; i < columns.Count; i++)
    {
      _grid.Columns.Add(new DataGridTemplateColumn
      {
        Header = columns[i],
        CellTemplate = CellTemplate(i),
        SortMemberPath = $"[{i}].FullText",
        IsReadOnly = true,
        Width = new DataGridLength(1, DataGridLengthUnitType.Auto),
        MaxWidth = MaxColumnWidth,
      });
    }
  }

  /// <summary>The cell template for one column position: the row's cell at that position,
  ///     rendered as text or as the button that opens it.</summary>
  private FuncDataTemplate<DatabaseRowViewModel> CellTemplate(int index) =>
      new((row, _) => CellControl(row, index));

  /// <summary>One cell's control: the text itself, or a button naming the value's length when
  ///     the cell is too long to show inline.</summary>
  private Control CellControl(DatabaseRowViewModel? row, int index)
  {
    if (row is null || index >= row.Cells.Count)
    {
      return new TextBlock();
    }

    DatabaseCellViewModel cell = row[index];
    if (!cell.IsLarge)
    {
      return new TextBlock
      {
        Text = cell.Display,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
      };
    }

    Button button = new()
    {
      Content = cell.Display,
      Tag = cell,
      Padding = new Thickness(6, 1),
      FontSize = 11,
      VerticalAlignment = VerticalAlignment.Center,
    };
    ToolTip.SetTip(button, "Show the whole value");
    button.Click += OnCellClick;
    return button;
  }

  /// <summary>Opens one large cell's whole value in its own window over the shell.</summary>
  private void OnCellClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: DatabaseCellViewModel cell }
        && TopLevel.GetTopLevel(this) is Window owner)
    {
      _ = ShowCellValueAsync(owner, cell);
    }
  }

  /// <summary>Shows one cell's whole value in a window owned by the shell.</summary>
  private static async Task ShowCellValueAsync(Window owner, DatabaseCellViewModel cell)
  {
    CellValueWindow dialog = new(new CellValueViewModel(cell));
    await dialog.ShowDialog(owner);
  }

  /// <summary>Opens one object's rows.</summary>
  private void OnObjectClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: DatabaseObjectRowViewModel row } && Vm is { } vm)
    {
      _ = vm.SelectAsync(row, CancellationToken.None);
    }
  }

  /// <summary>Re-reads the schema and row counts.</summary>
  private void OnRefreshClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { } vm)
    {
      _ = vm.RefreshAsync(CancellationToken.None);
    }
  }

  /// <summary>Appends the next page of the open object's rows.</summary>
  private void OnLoadMoreClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { } vm)
    {
      _ = vm.LoadMoreAsync(CancellationToken.None);
    }
  }

  /// <summary>Runs the statement in the query box.</summary>
  private void OnRunQueryClick(object? sender, RoutedEventArgs e) => RunQuery();

  /// <summary>Runs the statement in the query box. A statement the view-model refuses is
  ///     reported in QueryError, so nothing is returned to the caller.</summary>
  private void RunQuery()
  {
    if (Vm is { } vm && _editor is { } editor)
    {
      _ = vm.RunQueryAsync(editor.Text ?? string.Empty, CancellationToken.None);
    }
  }

  /// <summary>Enter runs the statement; Shift+Enter keeps the editor's newline. Ctrl+Space
  ///     opens the completion list.</summary>
  private void OnQueryKeyDown(object? sender, KeyEventArgs e)
  {
    if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
    {
      e.Handled = true;
      RunQuery();
    }
    else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
    {
      e.Handled = true;
      ShowCompletion();
    }
  }

  /// <summary>Opens the completion list as a word starts, and commits the selection when a
  ///     character that cannot continue a word is typed.</summary>
  private void OnQueryTextEntered(object? sender, TextInputEventArgs e)
  {
    if (e.Text is not { Length: > 0 } text)
    {
      return;
    }

    char c = text[0];
    if (char.IsLetter(c) || c == '_')
    {
      ShowCompletion();
    }
    else
    {
      _completion?.CompletionList.RequestInsertion(e);
    }
  }

  /// <summary>Shows the completion list over the SQLite keywords and the database's own table
  ///     and column names.</summary>
  private void ShowCompletion()
  {
    if (_editor is null || Vm is not { } vm)
    {
      return;
    }

    _completion?.Close();
    CompletionWindow window = new(_editor.TextArea);
    foreach (ICompletionData item in CompletionItems(vm))
    {
      window.CompletionList.CompletionData.Add(item);
    }

    if (window.CompletionList.CompletionData.Count == 0)
    {
      window.Close();
      return;
    }

    _completion = window;
    window.Closed += (_, _) =>
    {
      if (ReferenceEquals(_completion, window))
      {
        _completion = null;
      }
    };
    window.Show();
  }

  /// <summary>The words the query box completes: the keywords, then the database's tables, then
  ///     its columns, so a name outranks a keyword that shares its prefix.</summary>
  private static IEnumerable<ICompletionData> CompletionItems(DatabaseViewViewModel vm)
  {
    foreach (string keyword in SqliteKeywords.All)
    {
      yield return new SqlCompletionData(keyword, "keyword", priority: 0);
    }

    foreach (string table in vm.TableNames)
    {
      yield return new SqlCompletionData(table, "table", priority: 1);
    }

    foreach (string column in vm.ColumnNames)
    {
      yield return new SqlCompletionData(column, "column", priority: 2);
    }
  }

  /// <summary>Releases the highlighting and the view-model subscription when the view leaves
  ///     the tree.</summary>
  private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = null;
    _completion?.Close();
    _completion = null;
    _highlighting?.Dispose();
    _highlighting = null;
  }

  /// <summary>One completion entry: the word, what kind of word it is, and how it ranks against
  ///     the others.</summary>
  /// <param name="text">The word inserted into the query.</param>
  /// <param name="description">What kind of word it is.</param>
  /// <param name="priority">The ranking, higher first.</param>
  private sealed class SqlCompletionData(string text, string description, double priority)
      : ICompletionData
  {
    public IImage? Image => null;

    public string Text { get; } = text;

    public object Content => Text;

    public object Description { get; } = description;

    public double Priority { get; } = priority;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, Text);
  }
}
