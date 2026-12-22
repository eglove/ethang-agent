using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

/// <summary>The workspace's own tab: a Workspace page of at-a-glance cards and one page per
///     thing the cards lead to - CI, workflow runs, durable state and the experiment ledgers.
///     </summary>
internal sealed class Dashboard : UserControl
{
  private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7 };
  private readonly TabControl _tabs = new();
  private readonly SemaphoreSlim _gate = new(1, 1);
  private readonly CardsPage _cards;
  private readonly CiPage _ci;
  private readonly RunsPage _runs;
  private readonly StatePage _state;
  private readonly LedgerPage _ledgers;

  public Dashboard(IWorkspaceUiContext context)
  {
    _ci = new CiPage(context);
    _runs = new RunsPage(context, Report);
    _state = new StatePage(context);
    _ledgers = new LedgerPage(context);
    _cards = new CardsPage(context, new CardsNavigation(
        (repository, run) => _ = NavigateAsync(1, () => _ci.ShowRunAsync(repository, run)),
        (workflow, run) => _ = NavigateAsync(2, () => _runs.ShowRunAsync(workflow, run)),
        ledger => _ = NavigateAsync(4, () => _ledgers.ShowAsync(ledger)),
        query => _ = NavigateAsync(3, () => _state.SearchAsync(query))),
        Report);

    _tabs.Items.Add(Tab("Workspace", LucideIconKind.ChartBar, _cards));
    _tabs.Items.Add(Tab("CI", LucideIconKind.Activity, _ci));
    _tabs.Items.Add(Tab("Runs", LucideIconKind.Workflow, _runs));
    _tabs.Items.Add(Tab("State", LucideIconKind.KeyRound, _state));
    _tabs.Items.Add(Tab("Ledger", LucideIconKind.FlaskConical, _ledgers));
    _tabs.SelectionChanged += async (_, _) => await ActivateAsync();

    Button refresh = new()
    {
      Content = new StackPanel
      {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
          new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 13 },
          new TextBlock { Text = "Refresh" },
        },
      },
    };
    refresh.Click += async (_, _) => await RefreshAsync();

    StackPanel title = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    title.Children.Add(new LucideIcon { Kind = LucideIconKind.ChartBar, Size = 16 });
    title.Children.Add(new TextBlock
    {
      Text = "Workspace",
      FontWeight = FontWeight.SemiBold,
      FontSize = 14,
      VerticalAlignment = VerticalAlignment.Center,
    });
    title.Children.Add(new TextBlock
    {
      Text = context.WorkspaceRoot,
      Opacity = 0.6,
      FontSize = 12,
      VerticalAlignment = VerticalAlignment.Center,
    });

    DockPanel header = new() { Margin = new Thickness(16, 12, 16, 4) };
    DockPanel.SetDock(refresh, Dock.Right);
    header.Children.Add(refresh);
    header.Children.Add(title);

    _status.Margin = new Thickness(16, 4, 16, 10);

    DockPanel root = new();
    DockPanel.SetDock(header, Dock.Top);
    root.Children.Add(header);
    DockPanel.SetDock(_status, Dock.Bottom);
    root.Children.Add(_status);
    root.Children.Add(_tabs);
    Content = root;

    DetachedFromVisualTree += (_, _) => _runs.CancelSubscription();
    _ = RefreshAsync();
  }

  /// <summary>Reloads the cards and whichever page is showing.</summary>
  private async Task RefreshAsync()
  {
    await _gate.WaitAsync();
    try
    {
      _status.Text = "Loading\u2026";
      string? failures = await _cards.RefreshAsync();
      await LoadSelectedAsync();
      _status.Text = failures is null
          ? "Read at " + DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
          : failures;
    }
    finally
    {
      _gate.Release();
    }
  }

  /// <summary>Loads the selected page the first time it is shown.</summary>
  private async Task ActivateAsync()
  {
    if (Selected is null || Selected.Loaded)
    {
      return;
    }

    await _gate.WaitAsync();
    try
    {
      await LoadSelectedAsync();
    }
    finally
    {
      _gate.Release();
    }
  }

  /// <summary>Switches to a page and shows one thing on it, one load at a time.</summary>
  private async Task NavigateAsync(int tab, Func<Task> show)
  {
    _tabs.SelectedIndex = tab;
    await _gate.WaitAsync();
    try
    {
      await show();
    }
    finally
    {
      _gate.Release();
    }
  }

  private Task LoadSelectedAsync() => _tabs.SelectedIndex switch
  {
    1 => _ci.LoadAsync(),
    2 => _runs.LoadAsync(),
    3 => _state.LoadAsync(),
    4 => _ledgers.LoadAsync(),
    _ => Task.CompletedTask,
  };

  /// <summary>The page the tab control is showing, or null when it holds none.</summary>
  private IPage? Selected => _tabs.SelectedIndex switch
  {
    1 => _ci,
    2 => _runs,
    3 => _state,
    4 => _ledgers,
    _ => null,
  };

  private void Report(string message) => _status.Text = message;

  private static TabItem Tab(string title, LucideIconKind icon, Control content) => new()
  {
    Header = new StackPanel
    {
      Orientation = Orientation.Horizontal,
      Spacing = 6,
      Children =
      {
        new LucideIcon { Kind = icon, Size = 13 },
        new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center },
      },
    },
    Content = content,
  };
}

/// <summary>A page of the workspace tab: it loads once when first shown and again when the
///     panel is refreshed.</summary>
internal interface IPage
{
  bool Loaded { get; }

  Task LoadAsync();
}
