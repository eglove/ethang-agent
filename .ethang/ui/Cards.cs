using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

/// <summary>The workspace at a glance: git, the ledger, workflows and the app database,
///     read through the same seams the desktop's own views read through.</summary>
internal sealed class Dashboard : UserControl
{
  private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
  private static readonly IBrush Edge = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

  private readonly IWorkspaceUiContext _context;
  private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7 };
  private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };

  public Dashboard(IWorkspaceUiContext context)
  {
    _context = context;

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
    refresh.Click += async (_, _) => await LoadAsync();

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
    root.Children.Add(new ScrollViewer { Content = _cards, Padding = new Thickness(16, 8, 16, 8) });
    Content = root;

    _ = LoadAsync();
  }

  /// <summary>Reads every panel's source and rebuilds the cards.</summary>
  private async Task LoadAsync()
  {
    _status.Text = "Loading\u2026";
    _cards.Children.Clear();
    CancellationToken ct = CancellationToken.None;
    List<string> failures = [];

    Control[] cards =
    [
      await GitCardAsync(ct, failures),
      await LedgerCardAsync(ct, failures),
      await WorkflowsCardAsync(ct, failures),
      await DatabaseCardAsync(ct, failures),
    ];

    foreach (Control card in cards)
    {
      _cards.Children.Add(card);
    }

    _status.Text = failures.Count == 0
        ? "Everything read at " + DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
        : string.Join("; ", failures);
  }

  private async Task<Control> GitCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<GitRepositorySnapshot> snapshot = await _context.Git.GetSnapshotAsync(
        _context.WorkspaceRoot, ct);
    if (!snapshot.IsSuccess)
    {
      failures.Add("git: " + snapshot.Error!.Message);
      return Card(LucideIconKind.GitBranch, "Git", Line(snapshot.Error!.Message, 0.7));
    }

    GitRepositorySnapshot repo = snapshot.Value!;
    int changed = repo.Staged.Count + repo.Unstaged.Count + repo.Untracked.Count
        + repo.Conflicted.Count;
    List<Control> body =
    [
      Line(repo.IsDetached ? "detached at " + repo.HeadCommit?.Hash : repo.Branch, 1, 13),
      Line(changed.ToString(CultureInfo.InvariantCulture) + " changed files"
          + (repo.AheadBy > 0 ? ", " + repo.AheadBy + " ahead" : string.Empty)
          + (repo.BehindBy > 0 ? ", " + repo.BehindBy + " behind" : string.Empty), 0.7),
    ];

    Result<GitHistoryPage> history = await _context.Git.GetHistoryAsync(
        _context.WorkspaceRoot, null, 5, ct);
    if (history.IsSuccess)
    {
      foreach (GitHistoryEntry entry in history.Value!.Entries)
      {
        body.Add(Line(entry.ShortSha + "  " + entry.Subject, 0.85));
      }
    }
    else
    {
      failures.Add("history: " + history.Error!.Message);
    }

    return Card(LucideIconKind.GitBranch, "Git", [.. body]);
  }

  private async Task<Control> LedgerCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<IReadOnlyList<LedgerSummary>> ledgers = await _context.Ledger.ListAsync(ct);
    if (!ledgers.IsSuccess)
    {
      failures.Add("ledger: " + ledgers.Error!.Message);
      return Card(LucideIconKind.FlaskConical, "Ledger", Line(ledgers.Error!.Message, 0.7));
    }

    List<Control> body = [];
    if (ledgers.Value!.Count == 0)
    {
      body.Add(Line("No experiment ledgers yet.", 0.7));
    }

    foreach (LedgerSummary ledger in ledgers.Value!)
    {
      body.Add(Line(ledger.Slug + "  -  " + ledger.RecordCount.ToString(CultureInfo.InvariantCulture)
          + " records, " + ledger.OpenPredictions.ToString(CultureInfo.InvariantCulture)
          + " open predictions", 0.85));
    }

    return Card(LucideIconKind.FlaskConical, "Ledger", [.. body]);
  }

  private async Task<Control> WorkflowsCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, ct);
    if (!catalog.IsSuccess)
    {
      failures.Add("workflows: " + catalog.Error!.Message);
      return Card(LucideIconKind.Workflow, "Workflows", Line(catalog.Error!.Message, 0.7));
    }

    List<Control> body = [];
    if (catalog.Value!.Workflows.Count == 0)
    {
      body.Add(Line("No workflows defined.", 0.7));
    }

    foreach (WorkflowDefinition workflow in catalog.Value!.Workflows)
    {
      Result<IReadOnlyList<WorkflowRun>> runs = await _context.Workflows.ListRunsAsync(
          workflow.Id, ct);
      string latest = runs.IsSuccess && runs.Value!.Count > 0
          ? runs.Value!.OrderByDescending(run => run.Id).First().Status.ToString()
          : "never run";
      body.Add(WorkflowRow(workflow, latest));
    }

    return Card(LucideIconKind.Workflow, "Workflows", [.. body]);
  }

  /// <summary>One workflow's row: what it is, what it last did, and the button that starts a
  ///     run of it through the workspace's own graph runner.</summary>
  private Control WorkflowRow(WorkflowDefinition workflow, string latest)
  {
    Button run = new() { Content = "Run", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    run.Click += async (_, _) => await StartRunAsync(workflow);

    DockPanel row = new();
    DockPanel.SetDock(run, Dock.Right);
    row.Children.Add(run);
    row.Children.Add(Line(workflow.Name + "  v" + workflow.Version.ToString(CultureInfo.InvariantCulture)
        + "  -  " + latest, 0.85));
    return row;
  }

  /// <summary>Creates a run of one workflow and hands it to the graph runner.</summary>
  private async Task StartRunAsync(WorkflowDefinition workflow)
  {
    CancellationToken ct = CancellationToken.None;
    Result<WorkflowRun> created = await _context.Workflows.CreateRunAsync(
        WorkflowRun.New(workflow.Id, workflow.Version, null), ct);
    if (!created.IsSuccess)
    {
      _status.Text = "workflow: " + created.Error!.Message;
      return;
    }

    Result<bool> started = await _context.WorkflowRuns.StartAsync(created.Value.Id, ct);
    _status.Text = started.IsSuccess
        ? "started run #" + created.Value.Id.ToString(CultureInfo.InvariantCulture)
        : "workflow: " + started.Error!.Message;
  }

  private async Task<Control> DatabaseCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<SelfDatabaseSchema> schema = await _context.Database.DescribeAsync(true, ct);
    if (!schema.IsSuccess)
    {
      failures.Add("database: " + schema.Error!.Message);
      return Card(LucideIconKind.Database, "Database", Line(schema.Error!.Message, 0.7));
    }

    SelfDatabaseSchema described = schema.Value!;
    List<Control> body =
    [
      Line(described.Objects.Count.ToString(CultureInfo.InvariantCulture) + " objects, schema "
          + described.SchemaVersion, 0.7),
    ];

    foreach (SchemaObject table in described.Objects
        .Where(item => !item.IsView)
        .OrderByDescending(item => item.RowCount ?? 0)
        .Take(8))
    {
      body.Add(Line(table.Name + "  "
          + (table.RowCount?.ToString(CultureInfo.InvariantCulture) ?? "?"), 0.85));
    }

    return Card(LucideIconKind.Database, "Database", [.. body]);
  }

  private static Border Card(LucideIconKind icon, string title, params Control[] body)
  {
    StackPanel heading = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    heading.Children.Add(new LucideIcon { Kind = icon, Size = 15 });
    heading.Children.Add(new TextBlock
    {
      Text = title,
      FontWeight = FontWeight.SemiBold,
      FontSize = 13,
      VerticalAlignment = VerticalAlignment.Center,
    });

    StackPanel panel = new() { Spacing = 6 };
    panel.Children.Add(heading);
    foreach (Control line in body)
    {
      panel.Children.Add(line);
    }

    return new Border
    {
      Width = 380,
      Margin = new Thickness(0, 0, 14, 14),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Edge,
      Background = Fill,
      Child = panel,
    };
  }

  private static TextBlock Line(string text, double opacity = 1, double size = 12) =>
      new() { Text = text, Opacity = opacity, FontSize = size, TextWrapping = TextWrapping.Wrap };
}
