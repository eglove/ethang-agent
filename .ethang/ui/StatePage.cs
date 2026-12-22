using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

/// <summary>The State page: search the workspace's durable state and read one key's value.
///     </summary>
internal sealed class StatePage : UserControl, IPage
{
  private readonly IWorkspaceUiContext _context;
  private readonly TextBox _search = new() { Watermark = "Search state", FontSize = 12, Width = 320 };
  private readonly StackPanel _content = new() { Spacing = 6 };
  private string _query = string.Empty;

  public StatePage(IWorkspaceUiContext context)
  {
    _context = context;

    Button find = new() { Content = "Find", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    find.Click += async (_, _) => await SearchAsync(_search.Text ?? string.Empty);
    StackPanel bar = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    bar.Children.Add(_search);
    bar.Children.Add(find);

    Border pane = Ui.Pane(_content);
    Grid grid = new() { RowDefinitions = new RowDefinitions("Auto,*") };
    Border barBox = new() { Margin = new Thickness(16, 8, 16, 0), Child = bar };
    Grid.SetRow(barBox, 0);
    Grid.SetRow(pane, 1);
    grid.Children.Add(barBox);
    grid.Children.Add(pane);
    Content = grid;
  }

  /// <inheritdoc />
  public bool Loaded { get; private set; }

  /// <inheritdoc />
  public async Task LoadAsync()
  {
    Loaded = true;
    await RenderAsync();
  }

  /// <summary>Searches for <paramref name="query"/> and lists the hits.</summary>
  public async Task SearchAsync(string query)
  {
    _query = query;
    _search.Text = query;
    Loaded = true;
    await RenderAsync();
  }

  private async Task RenderAsync()
  {
    _content.Children.Clear();
    if (string.IsNullOrWhiteSpace(_query))
    {
      _content.Children.Add(Ui.Line("Search the workspace's durable state by key or value.", 0.7));
      return;
    }

    Result<IReadOnlyList<StateSearchHit>> hits = await _context.State.SearchKeysAsync(
        _context.WorkspaceId, _query, 20, CancellationToken.None);
    if (!hits.IsSuccess)
    {
      _content.Children.Add(Ui.Line(hits.Error!.Message, 0.8));
      return;
    }

    if (hits.Value!.Count == 0)
    {
      _content.Children.Add(Ui.Line("No state key matched.", 0.7));
      return;
    }

    foreach (StateSearchHit hit in hits.Value!)
    {
      StateSearchHit captured = hit;
      _content.Children.Add(Ui.RowButton(hit.Ns + "/" + hit.Name,
          () => ShowValueAsync(captured.Ns, captured.Name)));
    }
  }

  /// <summary>One key's value, with a way back to the search results.</summary>
  private async Task ShowValueAsync(string ns, string name)
  {
    _content.Children.Clear();
    _content.Children.Add(Ui.ActionButton("Back to results", LucideIconKind.Search, RenderAsync));

    StateKeyValue? key = await _context.State.GetKeyAsync(
        _context.WorkspaceId, ns, name, CancellationToken.None);
    if (key is null)
    {
      _content.Children.Add(Ui.Line("This key no longer exists.", 0.7));
      return;
    }

    _content.Children.Add(Ui.Line("State  " + ns + "/" + name, 1, 13));
    _content.Children.Add(Ui.Line("version " + key.Version.ToString(CultureInfo.InvariantCulture)
        + ", updated " + key.UpdatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        + ", " + key.Value.Length.ToString(CultureInfo.InvariantCulture) + " characters", 0.7));

    const int Limit = 20000;
    string value = key.Value.Length > Limit
        ? key.Value.Substring(0, Limit) + "\n... ("
            + (key.Value.Length - Limit).ToString(CultureInfo.InvariantCulture) + " more characters)"
        : key.Value;
    _content.Children.Add(new TextBox
    {
      Text = value,
      IsReadOnly = true,
      AcceptsReturn = true,
      TextWrapping = TextWrapping.Wrap,
      FontSize = 12,
    });
  }
}
