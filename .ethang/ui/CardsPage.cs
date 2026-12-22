using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

/// <summary>Where a card row leads: the page that shows it.</summary>
/// <param name="ShowCiRun">Opens a CI run's jobs on the CI page.</param>
/// <param name="ShowRun">Opens a workflow run's console on the Runs page.</param>
/// <param name="ShowLedger">Opens a ledger's records on the Ledger page.</param>
/// <param name="SearchState">Searches durable state on the State page.</param>
internal sealed record CardsNavigation(
    Action<Ci.Repository, Ci.Run> ShowCiRun,
    Action<WorkflowDefinition, WorkflowRun> ShowRun,
    Action<LedgerSummary> ShowLedger,
    Action<string> SearchState);

/// <summary>The workspace at a glance: git, CI, the ledger, workflows, durable state, the app
///     database and the usage shape, read through the same seams the desktop's own views read
///     through. A row that names something opens it on that thing's own page.</summary>
internal sealed class CardsPage : UserControl
{
  private readonly IWorkspaceUiContext _context;
  private readonly CardsNavigation _navigation;
  private readonly Action<string> _report;
  private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };

  public CardsPage(IWorkspaceUiContext context, CardsNavigation navigation, Action<string> report)
  {
    _context = context;
    _navigation = navigation;
    _report = report;
    Content = new ScrollViewer { Content = _cards, Padding = new Thickness(16, 8, 16, 8) };
  }

  /// <summary>Reads every card's source and rebuilds the grid; answers the failures, or null
  ///     when everything read.</summary>
  public async Task<string?> RefreshAsync()
  {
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

    return failures.Count == 0 ? null : string.Join("; ", failures);
  }

  private async Task<Control> GitCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<GitRepositorySnapshot> snapshot = await _context.Git.GetSnapshotAsync(
        _context.WorkspaceRoot, ct);
    if (!snapshot.IsSuccess)
    {
      failures.Add("git: " + snapshot.Error!.Message);
      return Ui.Card(LucideIconKind.GitBranch, "Git", Ui.Line(snapshot.Error!.Message, 0.7));
    }

    GitRepositorySnapshot repo = snapshot.Value!;
    int changed = repo.Staged.Count + repo.Unstaged.Count + repo.Untracked.Count
        + repo.Conflicted.Count;
    List<Control> body =
    [
      Ui.Line(repo.IsDetached ? "detached at " + repo.HeadCommit?.Hash : repo.Branch, 1, 13),
      Ui.Line(changed.ToString(CultureInfo.InvariantCulture) + " changed files"
          + (repo.AheadBy > 0 ? ", " + repo.AheadBy + " ahead" : string.Empty)
          + (repo.BehindBy > 0 ? ", " + repo.BehindBy + " behind" : string.Empty), 0.7),
    ];

    Result<GitHistoryPage> history = await _context.Git.GetHistoryAsync(
        _context.WorkspaceRoot, null, 5, ct);
    if (history.IsSuccess)
    {
      foreach (GitHistoryEntry entry in history.Value!.Entries)
      {
        body.Add(Ui.Line(entry.ShortSha + "  " + entry.Subject, 0.85));
      }
    }
    else
    {
      failures.Add("history: " + history.Error!.Message);
    }

    return Ui.Card(LucideIconKind.GitBranch, "Git", [.. body]);
  }

  /// <summary>The CI runs for the checked-out commit, falling back to the newest runs when
  ///     that commit has none yet. A run row opens its jobs on the CI page.</summary>
  private async Task<Control> CiCardAsync(CancellationToken ct, List<string> failures)
  {
    Ci.Answer<Ci.Repository> probe = await Ci.ProbeAsync(_context.WorkspaceRoot, ct);
    if (!probe.IsSuccess)
    {
      return Ui.Card(LucideIconKind.Activity, "CI", Ui.Line(probe.Error!, 0.7));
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

    List<Control> body = [Ui.Line(repository.NameWithOwner, 0.7)];
    if (shown.Count == 0)
    {
      body.Add(Ui.Line("No CI runs yet.", 0.7));
      return Ui.Card(LucideIconKind.Activity, "CI", [.. body]);
    }

    if (head is not null)
    {
      body.Add(Ui.Line(forThisCommit
          ? "commit " + Ui.Short(head)
          : "no run for " + Ui.Short(head) + "; showing the latest", 0.7));
    }

    foreach (Ci.Run run in shown)
    {
      Ci.Run captured = run;
      body.Add(Ui.RowButton(run.WorkflowName + "  -  " + run.Outcome + "  " + Ui.Short(run.HeadSha),
          () =>
          {
            _navigation.ShowCiRun(repository, captured);
            return Task.CompletedTask;
          }));
    }

    if (forThisCommit && shown.Any(run => run.IsCompleted && !run.IsSuccess))
    {
      body.Add(Ui.ActionButton("Resolve failure", LucideIconKind.Play,
          () => StartWorkflowAsync("Resolve a CI failure")));
    }

    return Ui.Card(LucideIconKind.Activity, "CI", [.. body]);
  }

  private async Task<Control> LedgerCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<IReadOnlyList<LedgerSummary>> ledgers = await _context.Ledger.ListAsync(ct);
    if (!ledgers.IsSuccess)
    {
      failures.Add("ledger: " + ledgers.Error!.Message);
      return Ui.Card(LucideIconKind.FlaskConical, "Ledger", Ui.Line(ledgers.Error!.Message, 0.7));
    }

    List<Control> body = [];
    if (ledgers.Value!.Count == 0)
    {
      body.Add(Ui.Line("No experiment ledgers yet.", 0.7));
    }

    foreach (LedgerSummary ledger in ledgers.Value!.Take(8))
    {
      LedgerSummary captured = ledger;
      body.Add(Ui.RowButton(ledger.Slug + "  -  " + ledger.RecordCount.ToString(CultureInfo.InvariantCulture)
          + " records, " + ledger.OpenPredictions.ToString(CultureInfo.InvariantCulture)
          + " open predictions", () =>
          {
            _navigation.ShowLedger(captured);
            return Task.CompletedTask;
          }));
    }

    if (ledgers.Value!.Count > 8)
    {
      body.Add(Ui.Line("and " + (ledgers.Value!.Count - 8).ToString(CultureInfo.InvariantCulture) + " more on the Ledger page", 0.6));
    }

    return Ui.Card(LucideIconKind.FlaskConical, "Ledger", [.. body]);
  }

  private async Task<Control> WorkflowsCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, ct);
    if (!catalog.IsSuccess)
    {
      failures.Add("workflows: " + catalog.Error!.Message);
      return Ui.Card(LucideIconKind.Workflow, "Workflows", Ui.Line(catalog.Error!.Message, 0.7));
    }

    List<Control> body = [];
    if (catalog.Value!.Workflows.Count == 0)
    {
      body.Add(Ui.Line("No workflows defined.", 0.7));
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

    return Ui.Card(LucideIconKind.Workflow, "Workflows", [.. body]);
  }

  /// <summary>One workflow's row: what it is, what it last did, the button that starts a run,
  ///     and the row itself opens the latest run on the Runs page.</summary>
  private Control WorkflowRow(WorkflowDefinition workflow, WorkflowRun? latest)
  {
    Button run = new() { Content = "Run", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    run.Click += async (_, _) => await StartRunAsync(workflow);

    string text = workflow.Name + "  v" + workflow.Version.ToString(CultureInfo.InvariantCulture)
        + "  -  " + (latest is null ? "never run" : latest.Status.ToString());
    Control label = latest is null
        ? Ui.Line(text, 0.85)
        : Ui.RowButton(text, () =>
        {
          _navigation.ShowRun(workflow, latest);
          return Task.CompletedTask;
        });

    DockPanel row = new();
    DockPanel.SetDock(run, Dock.Right);
    row.Children.Add(run);
    row.Children.Add(label);
    return row;
  }

  /// <summary>The workspace's durable state: how many keys it holds and which namespaces hold
  ///     them, with a search box that opens the State page on the hits.</summary>
  private async Task<Control> StateCardAsync(CancellationToken ct, List<string> failures)
  {
    IReadOnlyList<StateKeyValue> keys = await _context.State.ListKeysAsync(
        _context.WorkspaceId, null, ct);

    List<Control> body =
    [
      Ui.Line(keys.Count.ToString(CultureInfo.InvariantCulture) + " keys", 0.7),
    ];
    foreach (var group in keys.GroupBy(key => key.Ns).OrderByDescending(g => g.Count()).Take(6))
    {
      body.Add(Ui.Line(group.Key + "  " + group.Count().ToString(CultureInfo.InvariantCulture), 0.85));
    }

    TextBox search = new() { Watermark = "Search state", FontSize = 12 };
    Button find = new() { Content = "Find", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    find.Click += (_, _) => _navigation.SearchState(search.Text ?? string.Empty);
    StackPanel searchRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    searchRow.Children.Add(search);
    searchRow.Children.Add(find);
    body.Add(searchRow);

    return Ui.Card(LucideIconKind.KeyRound, "State", [.. body]);
  }

  private async Task<Control> DatabaseCardAsync(CancellationToken ct, List<string> failures)
  {
    Result<SelfDatabaseSchema> schema = await _context.Database.DescribeAsync(true, ct);
    if (!schema.IsSuccess)
    {
      failures.Add("database: " + schema.Error!.Message);
      return Ui.Card(LucideIconKind.Database, "Database", Ui.Line(schema.Error!.Message, 0.7));
    }

    SelfDatabaseSchema described = schema.Value!;
    List<Control> body =
    [
      Ui.Line(described.Objects.Count.ToString(CultureInfo.InvariantCulture) + " objects, schema "
          + described.SchemaVersion, 0.7),
    ];

    foreach (SchemaObject table in described.Objects
        .Where(item => !item.IsView)
        .OrderByDescending(item => item.RowCount ?? 0)
        .Take(8))
    {
      body.Add(Ui.Line(table.Name + "  "
          + (table.RowCount?.ToString(CultureInfo.InvariantCulture) ?? "?"), 0.85));
    }

    return Ui.Card(LucideIconKind.Database, "Database", [.. body]);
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
      return Ui.Card(LucideIconKind.Gauge, "Usage", Ui.Line(shape.Error!.Message, 0.7));
    }

    if (shape.Value is not CostShape measured)
    {
      return Ui.Card(LucideIconKind.Gauge, "Usage", Ui.Line("Nothing measured in this workspace yet.", 0.7));
    }

    return Ui.Card(LucideIconKind.Gauge, "Usage",
    [
      Ui.Line("workspace median call shape", 0.7),
      Ui.Line("cache hits  " + (measured.HitRate * 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%", 0.85),
      Ui.Line("output per input token  "
          + measured.OutputPerInputRatio.ToString("0.######", CultureInfo.InvariantCulture), 0.85),
    ]);
  }

  /// <summary>Creates a run of one workflow, hands it to the graph runner, and opens it on the
  ///     Runs page.</summary>
  private async Task StartRunAsync(WorkflowDefinition workflow)
  {
    CancellationToken ct = CancellationToken.None;
    Result<WorkflowRun> created = await _context.Workflows.CreateRunAsync(
        WorkflowRun.New(workflow.Id, workflow.Version, null), ct);
    if (!created.IsSuccess)
    {
      _report("workflow: " + created.Error!.Message);
      return;
    }

    Result<bool> started = await _context.WorkflowRuns.StartAsync(created.Value.Id, ct);
    _report(started.IsSuccess
        ? "started run #" + created.Value.Id.ToString(CultureInfo.InvariantCulture)
        : "workflow: " + started.Error!.Message);
    _navigation.ShowRun(workflow, created.Value);
  }

  /// <summary>Starts the workflow the catalog lists under <paramref name="name"/>.</summary>
  private async Task StartWorkflowAsync(string name)
  {
    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, CancellationToken.None);
    if (!catalog.IsSuccess)
    {
      _report("workflow: " + catalog.Error!.Message);
      return;
    }

    WorkflowDefinition? workflow = catalog.Value!.Workflows
        .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
    if (workflow is null)
    {
      _report("no workflow named '" + name + "' is defined in this workspace.");
      return;
    }

    await StartRunAsync(workflow);
  }
}
