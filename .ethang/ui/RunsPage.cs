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
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using Lucide.Avalonia;

/// <summary>The Runs page: the workspace's workflows on the left, and the console of the run
///     that is selected on the right - its controls, its nodes, its log, and the facts the
///     runner streams while the run advances.</summary>
internal sealed class RunsPage : UserControl, IPage
{
  private readonly IWorkspaceUiContext _context;
  private readonly Action<string> _report;
  private readonly StackPanel _workflows = new() { Spacing = 6 };
  private readonly TextBlock _consoleTitle = new() { FontSize = 13, FontWeight = FontWeight.SemiBold };
  private readonly StackPanel _console = new() { Spacing = 4 };
  private CancellationTokenSource? _subscription;

  public RunsPage(IWorkspaceUiContext context, Action<string> report)
  {
    _context = context;
    _report = report;

    Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("380,*") };
    Border left = new()
    {
      Margin = new Thickness(16, 8, 0, 8),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Ui.Edge,
      Background = Ui.Fill,
      Child = new ScrollViewer { Content = _workflows },
    };
    Border right = new()
    {
      Margin = new Thickness(12, 8, 16, 8),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Ui.Edge,
      Background = Ui.Fill,
      Child = new ScrollViewer
      {
        Content = new StackPanel
        {
          Spacing = 6,
          Children = { _consoleTitle, _console },
        },
      },
    };
    Grid.SetColumn(left, 0);
    Grid.SetColumn(right, 1);
    grid.Children.Add(left);
    grid.Children.Add(right);
    Content = grid;

    _consoleTitle.Text = "Run";
    _console.Children.Add(Ui.Line("Select a workflow run to watch it.", 0.7));
  }

  /// <inheritdoc />
  public bool Loaded { get; private set; }

  /// <inheritdoc />
  public async Task LoadAsync()
  {
    Loaded = true;
    _workflows.Children.Clear();
    CancellationToken ct = CancellationToken.None;

    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, ct);
    if (!catalog.IsSuccess)
    {
      _workflows.Children.Add(Ui.Line(catalog.Error!.Message, 0.8));
      return;
    }

    if (catalog.Value!.Workflows.Count == 0)
    {
      _workflows.Children.Add(Ui.Line("No workflows defined.", 0.7));
      return;
    }

    foreach (WorkflowDefinition workflow in catalog.Value.Workflows)
    {
      Result<IReadOnlyList<WorkflowRun>> runs = await _context.Workflows.ListRunsAsync(
          workflow.Id, ct);
      WorkflowRun? latest = runs.IsSuccess && runs.Value!.Count > 0
          ? runs.Value!.OrderByDescending(run => run.Id).First()
          : null;
      _workflows.Children.Add(WorkflowRow(workflow, latest));
    }
  }

  private Control WorkflowRow(WorkflowDefinition workflow, WorkflowRun? latest)
  {
    Button run = new() { Content = "Run", Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
    run.Click += async (_, _) => await StartAsync(workflow);

    string text = workflow.Name + "  v" + workflow.Version.ToString(CultureInfo.InvariantCulture)
        + "  -  " + (latest is null ? "never run" : latest.Status.ToString());
    Control label = latest is null
        ? Ui.Line(text, 0.85)
        : Ui.RowButton(text, () => ShowRunAsync(workflow, latest));

    DockPanel row = new();
    DockPanel.SetDock(run, Dock.Right);
    row.Children.Add(run);
    row.Children.Add(label);
    return row;
  }

  /// <summary>Shows one run's console and subscribes to the facts the runner streams.
  ///     </summary>
  public async Task ShowRunAsync(WorkflowDefinition workflow, WorkflowRun run)
  {
    CancelSubscription();
    _consoleTitle.Text = workflow.Name + "  -  run #" + run.Id.ToString(CultureInfo.InvariantCulture)
        + "  -  " + run.Status;
    _console.Children.Clear();

    StackPanel controls = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    controls.Children.Add(Ui.ActionButton("Resume", LucideIconKind.Play,
        async () => _report(Describe(await _context.WorkflowRuns.ResumeAsync(run.Id, CancellationToken.None), "resumed"))));
    controls.Children.Add(Ui.ActionButton("Pause", LucideIconKind.Pause,
        async () => _report(Describe(await _context.WorkflowRuns.PauseAsync(run.Id, CancellationToken.None), "paused"))));
    controls.Children.Add(Ui.ActionButton("Cancel", LucideIconKind.Square,
        async () => _report(Describe(await _context.WorkflowRuns.CancelAsync(run.Id, CancellationToken.None), "cancelled"))));
    _console.Children.Add(controls);

    StackPanel nodes = new() { Spacing = 2 };
    StackPanel log = new() { Spacing = 2 };
    _console.Children.Add(nodes);
    _console.Children.Add(log);

    Result<IReadOnlyList<WorkflowNodeState>> states = await _context.Workflows.ListNodeStatesAsync(
        run.Id, CancellationToken.None);
    if (states.IsSuccess)
    {
      foreach (WorkflowNodeState node in states.Value!)
      {
        nodes.Children.Add(Ui.Line(node.ActionId + "  -  " + node.Status, 0.85));
      }
    }

    Result<IReadOnlyList<WorkflowRunLogEntry>> entries = await _context.Workflows.ReadRunLogAsync(
        run.Id, CancellationToken.None);
    if (entries.IsSuccess)
    {
      foreach (WorkflowRunLogEntry entry in entries.Value!)
      {
        log.Children.Add(Ui.Line(entry.Text, 0.8));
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
        Dispatcher.UIThread.Post(() => log.Children.Add(Ui.Line("run stream: " + ex.Message, 0.8)));
      }
    });
  }

  /// <summary>One streamed fact: a node's state goes to the node list, a spoken line or a
  ///     run-level fact goes to the log.</summary>
  private static void AppendRunEvent(WorkflowGraphEvent fact, StackPanel nodes, StackPanel log)
  {
    switch (fact.Kind)
    {
      case WorkflowGraphEventKind.NodeStarted:
      case WorkflowGraphEventKind.NodeSucceeded:
      case WorkflowGraphEventKind.NodeFailed:
      case WorkflowGraphEventKind.NodeSkipped:
        nodes.Children.Add(Ui.Line((fact.ActionId ?? string.Empty) + "  -  " + fact.Kind, 0.85));
        break;
      default:
        log.Children.Add(Ui.Line(
            fact.Kind + (fact.Detail is null ? string.Empty : "  " + fact.Detail), 0.8));
        break;
    }
  }

  /// <summary>Creates a run of one workflow, hands it to the graph runner, and opens its
  ///     console.</summary>
  private async Task StartAsync(WorkflowDefinition workflow)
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
    await ShowRunAsync(workflow, created.Value);
  }

  /// <summary>Ends the run stream the console is subscribed to.</summary>
  public void CancelSubscription()
  {
    _subscription?.Cancel();
    _subscription?.Dispose();
    _subscription = null;
  }

  private static string Describe(Result<bool> outcome, string verb) =>
      outcome.IsSuccess ? verb : outcome.Error!.Message;
}
