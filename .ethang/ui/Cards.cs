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
using Avalonia.Threading;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

/// <summary>The workspace at a glance: git, CI, the ledger, workflows, durable state, the app
///     database and the usage shape, read through the same seams the desktop's own views read
///     through. A row that names something opens it in the detail pane below the cards.</summary>
internal sealed class Dashboard : UserControl
{
  private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
  private static readonly IBrush Edge = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

  private readonly IWorkspaceUiContext _context;
  private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7 };
  private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };
  private readonly TextBlock _detailTitle = new() { FontSize = 13, FontWeight = FontWeight.SemiBold };
  private readonly StackPanel _detail = new() { Spacing = 4 };
  private CancellationTokenSource? _subscription;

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

    _detailTitle.Text = "Detail";
    _detail.Children.Add(Line("Select a CI run, a workflow run, a ledger or a state key.", 0.7));
    Border detailPane = new()
    {
      Margin = new Thickness(16, 0, 16, 8),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Edge,
      Background = Fill,
      Child = new ScrollViewer
      {
        Content = new StackPanel
        {
          Spacing = 6,
          Children = { _detailTitle, _detail },
        },
      },
    };

    ScrollViewer cardScroll = new()
    {
      Content = _cards,
      Padding = new Thickness(16, 8, 16, 8),
      MaxHeight = 420,
    };

    Grid body = new() { RowDefinitions = new RowDefinitions("Auto,*") };
    Grid.SetRow(cardScroll, 0);
    Grid.SetRow(detailPane, 1);
    body.Children.Add(cardScroll);
    body.Children.Add(detailPane);

    DockPanel root = new();
    DockPanel.SetDock(header, Dock.Top);
    root.Children.Add(header);
    DockPanel.SetDock(_status, Dock.Bottom);
    root.Children.Add(_status);
    root.Children.Add(body);
    Content = root;

    DetachedFromVisualTree += (_, _) => CancelSubscription();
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
      await CiCardAsync(ct, failures),
      await LedgerCardAsync(ct, failures),
      await WorkflowsCardAsync(ct, failures),
      await StateCardAsync(ct, failures),
      await DatabaseCardAsync(ct, failures),
      await UsageCardAsync(ct, failures),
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

  /// <summary>The CI runs for the checked-out commit, falling back to the newest runs when
  ///     that commit has none yet. A run row opens its jobs in the detail pane.</summary>
  private async Task<Control> CiCardAsync(CancellationToken ct, List<string> failures)
  {
    Ci.Answer<Ci.Repository> probe = await Ci.ProbeAsync(_context.WorkspaceRoot, ct);
    if (!probe.IsSuccess)
    {
      return Card(LucideIconKind.Activity, "CI", Line(probe.Error!, 0.7));
    }

    Ci.Repository repository = probe.Value!;
    string? head = null;
    Result<GitRepositorySnapshot> snapshot = await _context.Git.GetSnapshotAsync(
        _context.WorkspaceRoot, ct);
    if (snapshot.IsSuccess)
    {
      head = snapshot.Value!.HeadCommit?.Hash;
    }

    IReadOnlyList<Ci.Run> shown = [];
    bool forThisCommit = false;
    if (head is not null)
    {
      Ci.Answer<IReadOnlyList<Ci.Run>> forHead = await Ci.ListRunsAsync(
          _context.WorkspaceRoot, repository.Selector, head, 6, ct);
      if (forHead.IsSuccess)
      {
        shown = forHead.Value!;
        forThisCommit = shown.Count > 0;
      }
      else
      {
        failures.Add("ci: " + forHead.Error!);
      }
    }

    if (shown.Count == 0)
    {
      Ci.Answer<IReadOnlyList<Ci.Run>> latest = await Ci.ListRunsAsync(
          _context.WorkspaceRoot, repository.Selector, null, 5, ct);
      if (latest.IsSuccess)
      {
        shown = latest.Value!;
      }
      else
      {
        failures.Add("ci: " + latest.Error!);
      }
    }

    List<Control> body = [Line(repository.NameWithOwner, 0.7)];
    if (shown.Count == 0)
    {
      body.Add(Line("No CI runs yet.", 0.7));
      return Card(LucideIconKind.Activity, "CI", [.. body]);
    }

    if (head is not null)
    {
      body.Add(Line(forThisCommit
          ? "commit " + Short(head)
          : "no run for " + Short(head) + "; showing the latest", 0.7));
    }

    foreach (Ci.Run run in shown)
    {
      Ci.Run captured = run;
      body.Add(RowButton(run.WorkflowName + "  -  " + run.Outcome + "  " + Short(run.HeadSha),
          () => ShowRunJobsAsync(repository, captured)));
    }

    if (forThisCommit && shown.Any(run => run.IsCompleted && !run.IsSuccess))
    {
      body.Add(ActionButton("Resolve failure", LucideIconKind.Play,
          () => StartWorkflowAsync("Resolve a CI failure")));
    }

    return Card(LucideIconKind.Activity, "CI", [.. body]);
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
      LedgerSummary captured = ledger;
      body.Add(RowButton(ledger.Slug + "  -  " + ledger.RecordCount.ToString(CultureInfo.InvariantCulture)
          + " records, " + ledger.OpenPredictions.ToString(CultureInfo.InvariantCulture)
          + " open predictions", () => ShowLedgerAsync(captured)));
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
      WorkflowRun? latest = runs.IsSuccess && runs.Value!.Count > 0
          ? runs.Value!.OrderByDescending(run => run.Id).First()
          : null;
      body.Add(WorkflowRow(workflow, latest));
    }

    return Card(LucideIconKind.Workflow, "Workflows", [.. body]);
  }

  /// <summary>One workflow's row: what it is, what it last did, the button that starts a run,
  ///     and the row itself opens the latest run's console.</summary>
  private Control WorkflowRow(WorkflowDefinition workflow, WorkflowRun? latest)
  {
    Button run = new() { Content = "Run", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    run.Click += async (_, _) => await StartRunAsync(workflow);

    string text = workflow.Name + "  v" + workflow.Version.ToString(CultureInfo.InvariantCulture)
        + "  -  " + (latest is null ? "never run" : latest.Status.ToString());
    Control label = latest is null
        ? Line(text, 0.85)
        : RowButton(text, () => ShowRunAsync(workflow, latest));

    DockPanel row = new();
    DockPanel.SetDock(run, Dock.Right);
    row.Children.Add(run);
    row.Children.Add(label);
    return row;
  }

  /// <summary>The workspace's durable state: how many keys it holds and which namespaces hold
  ///     them, with a search box that opens a hit's value in the detail pane.</summary>
  private async Task<Control> StateCardAsync(CancellationToken ct, List<string> failures)
  {
    IReadOnlyList<StateKeyValue> keys = await _context.State.ListKeysAsync(
        _context.WorkspaceId, null, ct);

    List<Control> body =
    [
      Line(keys.Count.ToString(CultureInfo.InvariantCulture) + " keys", 0.7),
    ];
    foreach (var group in keys.GroupBy(key => key.Ns).OrderByDescending(g => g.Count()).Take(6))
    {
      body.Add(Line(group.Key + "  " + group.Count().ToString(CultureInfo.InvariantCulture), 0.85));
    }

    TextBox search = new() { Watermark = "Search state", FontSize = 12 };
    Button find = new() { Content = "Find", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    find.Click += async (_, _) => await SearchStateAsync(search.Text ?? string.Empty);
    StackPanel searchRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    searchRow.Children.Add(search);
    searchRow.Children.Add(find);
    body.Add(searchRow);

    return Card(LucideIconKind.KeyRound, "State", [.. body]);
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

  /// <summary>What this workspace's calls look like: the median call shape the usage ledger
  ///     measured. A workspace with no qualifying rows says so rather than showing zeros.
  ///     </summary>
  private async Task<Control> UsageCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<CostShape?> shape = await _context.Usage.WorkspaceShapeAsync(ct);
    if (!shape.IsSuccess)
    {
      failures.Add("usage: " + shape.Error!.Message);
      return Card(LucideIconKind.Gauge, "Usage", Line(shape.Error!.Message, 0.7));
    }

    if (shape.Value is not CostShape measured)
    {
      return Card(LucideIconKind.Gauge, "Usage", Line("Nothing measured in this workspace yet.", 0.7));
    }

    return Card(LucideIconKind.Gauge, "Usage",
    [
      Line("workspace median call shape", 0.7),
      Line("cache hits  " + (measured.HitRate * 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%", 0.85),
      Line("output per input token  "
          + measured.OutputPerInputRatio.ToString("0.######", CultureInfo.InvariantCulture), 0.85),
    ]);
  }

  /// <summary>One CI run's jobs in the detail pane.</summary>
  private async Task ShowRunJobsAsync(Ci.Repository repository, Ci.Run run)
  {
    CancelSubscription();
    _detailTitle.Text = "CI  " + run.WorkflowName + "  -  " + run.Outcome + "  " + Short(run.HeadSha);
    _detail.Children.Clear();
    _detail.Children.Add(Line(run.Url, 0.6));

    Ci.Answer<IReadOnlyList<Ci.Job>> jobs = await Ci.ListJobsAsync(
        _context.WorkspaceRoot, repository.Selector, run.Id, CancellationToken.None);
    if (!jobs.IsSuccess)
    {
      _detail.Children.Add(Line("jobs: " + jobs.Error!, 0.8));
      return;
    }

    foreach (Ci.Job job in jobs.Value!)
    {
      _detail.Children.Add(Line((job.IsFailed ? "failed  " : "ok  ") + job.Name + "  -  " + job.Outcome,
          job.IsFailed ? 1 : 0.85));
    }
  }

  /// <summary>One ledger's records in the detail pane.</summary>
  private async Task ShowLedgerAsync(LedgerSummary ledger)
  {
    CancelSubscription();
    _detailTitle.Text = "Ledger  " + ledger.Slug;
    _detail.Children.Clear();

    Result<ExperimentLedgerSnapshot> snapshot = await _context.Ledger.ReadAsync(
        ledger.Key, CancellationToken.None);
    if (!snapshot.IsSuccess)
    {
      _detail.Children.Add(Line(snapshot.Error!.Message, 0.8));
      return;
    }

    _detail.Children.Add(Line(snapshot.Value!.RecordCount.ToString(CultureInfo.InvariantCulture)
        + " records, " + snapshot.Value.OpenPredictions.ToString(CultureInfo.InvariantCulture)
        + " open predictions", 0.7));
    foreach (ExperimentLedgerLine line in snapshot.Value.Lines)
    {
      _detail.Children.Add(Line(line.Raw, line.IsRefuted ? 1 : 0.85));
    }
  }

  /// <summary>A run's console: its controls, its nodes, its log, and the facts the runner
  ///     streams while the run advances.</summary>
  private async Task ShowRunAsync(WorkflowDefinition workflow, WorkflowRun run)
  {
    CancelSubscription();
    _detailTitle.Text = workflow.Name + "  -  run #" + run.Id.ToString(CultureInfo.InvariantCulture)
        + "  -  " + run.Status;
    _detail.Children.Clear();

    StackPanel controls = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    controls.Children.Add(ActionButton("Resume", LucideIconKind.Play,
        async () => Report(await _context.WorkflowRuns.ResumeAsync(run.Id, CancellationToken.None), "resumed")));
    controls.Children.Add(ActionButton("Pause", LucideIconKind.Pause,
        async () => Report(await _context.WorkflowRuns.PauseAsync(run.Id, CancellationToken.None), "paused")));
    controls.Children.Add(ActionButton("Cancel", LucideIconKind.Square,
        async () => Report(await _context.WorkflowRuns.CancelAsync(run.Id, CancellationToken.None), "cancelled")));
    _detail.Children.Add(controls);

    StackPanel nodes = new() { Spacing = 2 };
    StackPanel log = new() { Spacing = 2 };
    _detail.Children.Add(nodes);
    _detail.Children.Add(log);

    Result<IReadOnlyList<WorkflowNodeState>> states = await _context.Workflows.ListNodeStatesAsync(
        run.Id, CancellationToken.None);
    if (states.IsSuccess)
    {
      foreach (WorkflowNodeState node in states.Value!)
      {
        nodes.Children.Add(Line(node.ActionId + "  -  " + node.Status, 0.85));
      }
    }

    Result<IReadOnlyList<WorkflowRunLogEntry>> entries = await _context.Workflows.ReadRunLogAsync(
        run.Id, CancellationToken.None);
    if (entries.IsSuccess)
    {
      foreach (WorkflowRunLogEntry entry in entries.Value!)
      {
        log.Children.Add(Line(entry.Text, 0.8));
      }
    }

    CancellationTokenSource subscription = new();
    _subscription = subscription;
    _ = Task.Run(async () =>
    {
      try
      {
        await foreach (WorkflowGraphEvent fact in _context.WorkflowRuns.EventsAsync(
            run.Id, subscription.Token))
        {
          Dispatcher.UIThread.Post(() => AppendRunEvent(fact, nodes, log));
        }
      }
      catch (OperationCanceledException)
      {
        // The pane moved on or the tab closed; the stream ends with the subscription.
      }
      catch (Exception ex)
      {
        Dispatcher.UIThread.Post(() => log.Children.Add(Line("run stream: " + ex.Message, 0.8)));
      }
    });
  }

  /// <summary>One streamed fact: a node's state goes to the node list, a spoken line goes to
  ///     the log, and a run-level fact goes to the log.</summary>
  private static void AppendRunEvent(WorkflowGraphEvent fact, StackPanel nodes, StackPanel log)
  {
    switch (fact.Kind)
    {
      case WorkflowGraphEventKind.NodeStarted:
      case WorkflowGraphEventKind.NodeSucceeded:
      case WorkflowGraphEventKind.NodeFailed:
      case WorkflowGraphEventKind.NodeSkipped:
        nodes.Children.Add(Line((fact.ActionId ?? "") + "  -  " + fact.Kind, 0.85));
        break;
      default:
        log.Children.Add(Line(fact.Kind + (fact.Detail is null ? string.Empty : "  " + fact.Detail), 0.8));
        break;
    }
  }

  /// <summary>Searches the workspace's state and lists the hits in the detail pane.</summary>
  private async Task SearchStateAsync(string query)
  {
    CancelSubscription();
    _detailTitle.Text = "State search  " + query;
    _detail.Children.Clear();
    if (string.IsNullOrWhiteSpace(query))
    {
      _detail.Children.Add(Line("Type something to search for.", 0.7));
      return;
    }

    Result<IReadOnlyList<StateSearchHit>> hits = await _context.State.SearchKeysAsync(
        _context.WorkspaceId, query, 20, CancellationToken.None);
    if (!hits.IsSuccess)
    {
      _detail.Children.Add(Line(hits.Error!.Message, 0.8));
      return;
    }

    if (hits.Value!.Count == 0)
    {
      _detail.Children.Add(Line("No state key matched.", 0.7));
      return;
    }

    foreach (StateSearchHit hit in hits.Value!)
    {
      StateSearchHit captured = hit;
      _detail.Children.Add(RowButton(hit.Ns + "/" + hit.Name,
          () => ShowStateValueAsync(captured.Ns, captured.Name)));
    }
  }

  /// <summary>One state key's value in the detail pane.</summary>
  private async Task ShowStateValueAsync(string ns, string name)
  {
    CancelSubscription();
    _detailTitle.Text = "State  " + ns + "/" + name;
    _detail.Children.Clear();

    StateKeyValue? key = await _context.State.GetKeyAsync(
        _context.WorkspaceId, ns, name, CancellationToken.None);
    if (key is null)
    {
      _detail.Children.Add(Line("This key no longer exists.", 0.7));
      return;
    }

    _detail.Children.Add(Line("version " + key.Version.ToString(CultureInfo.InvariantCulture)
        + ", updated " + key.UpdatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        + ", " + key.Value.Length.ToString(CultureInfo.InvariantCulture) + " characters", 0.7));

    const int Limit = 20000;
    string value = key.Value.Length > Limit
        ? key.Value.Substring(0, Limit) + "\n... (" + (key.Value.Length - Limit).ToString(CultureInfo.InvariantCulture) + " more characters)"
        : key.Value;
    _detail.Children.Add(new TextBox
    {
      Text = value,
      IsReadOnly = true,
      AcceptsReturn = true,
      TextWrapping = TextWrapping.Wrap,
      FontSize = 12,
      MaxHeight = 320,
    });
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
    if (started.IsSuccess)
    {
      await ShowRunAsync(workflow, created.Value);
    }
  }

  /// <summary>Starts the workflow the catalog lists under <paramref name="name"/>.</summary>
  private async Task StartWorkflowAsync(string name)
  {
    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, CancellationToken.None);
    if (!catalog.IsSuccess)
    {
      _status.Text = "workflow: " + catalog.Error!.Message;
      return;
    }

    WorkflowDefinition? workflow = catalog.Value!.Workflows
        .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
    if (workflow is null)
    {
      _status.Text = "no workflow named '" + name + "' is defined in this workspace.";
      return;
    }

    await StartRunAsync(workflow);
  }

  /// <summary>Shows a run command's outcome on the status line.</summary>
  private void Report(Result<bool> outcome, string verb) =>
      _status.Text = outcome.IsSuccess
          ? verb
          : outcome.Error!.Message;

  private void CancelSubscription()
  {
    _subscription?.Cancel();
    _subscription?.Dispose();
    _subscription = null;
  }

  private static string Short(string sha) => sha.Length > 8 ? sha.Substring(0, 8) : sha;

  private static Button RowButton(string text, Func<Task> onClick)
  {
    Button button = new()
    {
      Content = Line(text, 0.85),
      Padding = new Thickness(0),
      Background = Brushes.Transparent,
      BorderThickness = new Thickness(0),
      HorizontalAlignment = HorizontalAlignment.Stretch,
      HorizontalContentAlignment = HorizontalAlignment.Left,
    };
    button.Click += async (_, _) => await onClick();
    return button;
  }

  private static Button ActionButton(string text, LucideIconKind icon, Func<Task> onClick)
  {
    Button button = new()
    {
      Padding = new Thickness(8, 2, 8, 2),
      FontSize = 11,
      Content = new StackPanel
      {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
          new LucideIcon { Kind = icon, Size = 12 },
          new TextBlock { Text = text },
        },
      },
    };
    button.Click += async (_, _) => await onClick();
    return button;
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
