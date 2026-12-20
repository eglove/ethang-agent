using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Database tab, asserted against the real rendered tree: the object list sits
///     beside the result grid, a click on an object loads its rows into the grid, the query box
///     is a real editor, and a refused statement renders its error beside the grid.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class DatabaseViewRenderingTests
{
  private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

  private static Window Show(AgentTabViewModel tab)
  {
    tab.Workbench.Select(WorkspaceView.Database);
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return window;
  }

  [AvaloniaFact]
  public void ClickingAnObject_RendersItsRowsIntoTheGrid()
  {
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("20260101000000_Test",
      [
        new SchemaObject("agents", false, 2,
            [new SchemaColumn("id", "TEXT", true, true, null),
             new SchemaColumn("name", "TEXT", false, false, null)],
            []),
        new SchemaObject("state_keys", false, 0,
            [new SchemaColumn("key", "TEXT", true, true, null)],
            []),
      ]),
      TablePage = new SelfQueryResult(["id", "name"],
          [
            [new SelfQueryCell("a1", null), new SelfQueryCell("first", null)],
            [new SelfQueryCell("a2", null), new SelfQueryCell("second", null)],
          ],
          Truncated: false),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      ItemsControl list = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "ObjectList");
      Assert.True(list.IsEffectivelyVisible, "the object list must render");
      Assert.Equal(2, list.ItemCount);

      Button row = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is DatabaseObjectRowViewModel);
      row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Dispatcher.UIThread.RunJobs();

      DataGrid grid = window.GetVisualDescendants().OfType<DataGrid>()
          .First(control => control.Name == "ResultGrid");
      Assert.True(grid.IsEffectivelyVisible, "the grid must render once an object is open");
      Assert.Equal(2, grid.Columns.Count);
      Assert.Equal("id", grid.Columns[0].Header);
      Assert.Equal("name", grid.Columns[1].Header);
      Assert.Equal(2, grid.ItemsSource!.Cast<object>().Count());
      Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
          block => block.Text == "first");

      Button open = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is DatabaseObjectRowViewModel);
      Assert.True(open.Classes.Contains("selected"),
          "the open object's row must carry the selected class");
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public void TheQueryBox_IsAnEditor_AndARefusedStatementShowsItsError()
  {
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("none",
          [new SchemaObject("agents", false, 0, [new SchemaColumn("id", "TEXT", true, true, null)], [])]),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>()
          .First(control => control.Name == "QueryEditor");
      Assert.True(editor.IsEffectivelyVisible, "the query box must render");

      tab.Workbench.Database.RunQueryAsync("DELETE FROM agents", Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
          block => block.IsEffectivelyVisible
              && block.Text is { } text
              && text.Contains("SELECT", StringComparison.Ordinal));
      Assert.Empty(access.QueryCalls);
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public void TypingInTheQueryBox_OpensCompletionOverKeywordsAndTableNames()
  {
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("none",
      [
        new SchemaObject("agents", false, 0,
            [new SchemaColumn("workspace_id", "TEXT", true, false, null)], []),
      ]),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>()
          .First(control => control.Name == "QueryEditor");
      editor.TextArea.RaiseEvent(new Avalonia.Input.TextInputEventArgs
      {
        RoutedEvent = Avalonia.Input.InputElement.TextInputEvent,
        Text = "S",
      });
      Dispatcher.UIThread.RunJobs();

      CompletionList list = window.GetVisualDescendants().OfType<CompletionList>().FirstOrDefault()
          ?? throw new InvalidOperationException("the completion list did not open");
      string[] offered = [.. list.CompletionData.Select(item => item.Text)];
      Assert.Contains("SELECT", offered);
      Assert.Contains("agents", offered);
      Assert.Contains("workspace_id", offered);
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public void AHugeCell_RendersAButtonInABoundedColumn_NotItsText()
  {
    string huge = new('x', 50_000);
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("none",
      [
        new SchemaObject("agent_messages", false, 500_000,
            [new SchemaColumn("content", "TEXT", true, false, null)], []),
      ]),
      TablePage = new SelfQueryResult(["content"],
          [[new SelfQueryCell(huge, null)]], Truncated: true),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      OpenFirstObject(window);

      DataGrid grid = window.GetVisualDescendants().OfType<DataGrid>()
          .First(control => control.Name == "ResultGrid");
      Assert.True(grid.Columns[0].ActualWidth <= 400,
          $"a column must not grow past its bound, got {grid.Columns[0].ActualWidth}");
      Button cell = CellButton(window);
      Assert.Equal("Show 50,000 chars", cell.Content);
      Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(),
          block => block.Text is { } text && text.StartsWith("xxx", StringComparison.Ordinal));
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public void ClickingACellButton_OpensTheWholeValueWithItsGrammar()
  {
    string markdown = "# Title\n\n" + new string('x', 1_000);
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("none",
      [
        new SchemaObject("agent_messages", false, 1,
            [new SchemaColumn("content", "TEXT", true, false, null)], []),
      ]),
      TablePage = new SelfQueryResult(["content"],
          [[new SelfQueryCell(markdown, null)]], Truncated: false),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      OpenFirstObject(window);
      CellButton(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Dispatcher.UIThread.RunJobs();

      CellValueWindow dialog = Assert.Single(window.OwnedWindows.OfType<CellValueWindow>());
      TextEditor editor = dialog.FindControl<TextEditor>("ValueEditor")
          ?? throw new InvalidOperationException("the value editor did not render");
      Assert.Equal(markdown, editor.Text);
      Assert.Equal("md", ((CellValueViewModel)dialog.DataContext!).LanguageExtension);
      Assert.Contains(editor.TextArea.TextView.LineTransformers,
          transformer => transformer is TextMateColoringTransformer);
      Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
          block => block.Text is { } heading
              && heading.Contains("content", StringComparison.Ordinal)
              && heading.Contains("Markdown", StringComparison.Ordinal));
      dialog.Close();
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public void AShortCell_RendersItsTextWithNoCellButton()
  {
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("none",
      [
        new SchemaObject("agents", false, 1,
            [new SchemaColumn("name", "TEXT", true, false, null)], []),
      ]),
      TablePage = new SelfQueryResult(["name"],
          [[new SelfQueryCell("first", null)]], Truncated: false),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      OpenFirstObject(window);

      Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
          block => block.Text == "first");
      Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
          button => button.Tag is DatabaseCellViewModel);
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public void SortingAColumn_OrdersTheRowsByTheCellsWholeText()
  {
    FakeSelfDatabaseAccess access = new()
    {
      Schema = new SelfDatabaseSchema("none",
      [
        new SchemaObject("agents", false, 2,
            [new SchemaColumn("name", "TEXT", true, false, null)], []),
      ]),
      TablePage = new SelfQueryResult(["name"],
          [[new SelfQueryCell("beta", null)], [new SelfQueryCell("alpha", null)]], Truncated: false),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithDatabase(access);
    Window window = Show(tab);
    try
    {
      tab.Workbench.Database.RefreshAsync(Ct).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      OpenFirstObject(window);
      DataGrid grid = window.GetVisualDescendants().OfType<DataGrid>()
          .First(control => control.Name == "ResultGrid");
      grid.Columns[0].Sort();
      Dispatcher.UIThread.RunJobs();

      string[] shown =
      [
        .. window.GetVisualDescendants().OfType<TextBlock>()
            .Select(block => block.Text)
            .Where(text => text is "alpha" or "beta")
            .Select(text => text!),
      ];
      Assert.True(shown.Length >= 2, "both rows must render");
      Assert.Equal(["alpha", "beta"], shown[..2]);
    }
    finally
    {
      window.Close();
    }
  }
  /// <summary>Opens the first object in the rail, so the grid shows its rows.</summary>
  private static void OpenFirstObject(Window window)
  {
    Button row = window.GetVisualDescendants().OfType<Button>()
        .First(button => button.Tag is DatabaseObjectRowViewModel);
    row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();
  }

  /// <summary>The one cell button the grid rendered.</summary>
  private static Button CellButton(Window window) =>
      window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is DatabaseCellViewModel);

  /// <summary>The read-only seam, scripted: every call is recorded so a test can assert what
  ///     was asked and that a refused statement never reached the database.</summary>
  private sealed class FakeSelfDatabaseAccess : ISelfDatabaseAccess
  {
    public SelfDatabaseSchema? Schema { get; init; }
    public SelfQueryResult? TablePage { get; init; }
    public List<(string Sql, int MaxRows)> QueryCalls { get; } = [];

    public Task<Result<SelfDatabaseSchema>> DescribeAsync(bool includeCounts, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Schema ?? new SelfDatabaseSchema("none", [])));

    public Task<Result<SelfQueryResult>> QueryAsync(string sql, int maxRows, CancellationToken ct = default)
    {
      QueryCalls.Add((sql, maxRows));
      return Task.FromResult(Result.Success(new SelfQueryResult([], [], false)));
    }

    public Task<Result<SelfQueryResult>> ReadTablePageAsync(string table, int limit, int offset,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(TablePage ?? new SelfQueryResult([], [], false)));
  }
}
