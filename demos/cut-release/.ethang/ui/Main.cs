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
using eThangAgent.WorkspaceUiDomain;
using Lucide.Avalonia;

// The release panel: what the maintainer looks at before pressing the button.
//
// Branch, changed files and the last run's steps come from the workspace's own seams -
// git, the workflow store and its journal - with no port, token or HTTP client between
// the panel and the workspace.

public sealed class WorkspaceUi : IWorkspaceUiEntry
{
  public Control Create(IWorkspaceUiContext context) => new ReleasePanel(context);
}

internal sealed class ReleasePanel : UserControl
{
  private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128));
  private static readonly IBrush Edge = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
  private static readonly IBrush Good = new SolidColorBrush(Color.FromArgb(255, 95, 209, 139));
  private static readonly IBrush Bad = new SolidColorBrush(Color.FromArgb(255, 255, 107, 107));

  private readonly IWorkspaceUiContext _context;
  private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.6 };
  private readonly StackPanel _body = new() { Spacing = 14 };
  private readonly Button _cut;

  public ReleasePanel(IWorkspaceUiContext context)
  {
    _context = context;

    _cut = new Button
    {
      Content = new StackPanel
      {
        Orientation = Orientation.Horizontal,
        Spacing = 7,
        Children =
        {
          new LucideIcon { Kind = LucideIconKind.Tag, Size = 13 },
          new TextBlock { Text = "Cut release", VerticalAlignment = VerticalAlignment.Center },
        },
      },
      Padding = new Thickness(12, 6, 14, 6),
    };
    _cut.Click += async (_, _) => await CutReleaseAsync();

    StackPanel title = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    title.Children.Add(new LucideIcon { Kind = LucideIconKind.Rocket, Size = 16 });
    title.Children.Add(new TextBlock
    {
      Text = "Release",
      FontWeight = FontWeight.SemiBold,
      FontSize = 14,
      VerticalAlignment = VerticalAlignment.Center,
    });
    title.Children.Add(new TextBlock
    {
      Text = context.WorkspaceRoot,
      Opacity = 0.5,
      FontSize = 12,
      VerticalAlignment = VerticalAlignment.Center,
    });

    DockPanel header = new() { Margin = new Thickness(16, 12, 16, 6) };
    DockPanel.SetDock(_cut, Dock.Right);
    header.Children.Add(_cut);
    header.Children.Add(title);

    _status.Margin = new Thickness(16, 2, 16, 10);

    DockPanel root = new();
    DockPanel.SetDock(header, Dock.Top);
    root.Children.Add(header);
    DockPanel.SetDock(_status, Dock.Bottom);
    root.Children.Add(_status);
    root.Children.Add(new ScrollViewer
    {
      Content = _body,
      Padding = new Thickness(16, 4, 16, 8),
    });
    Content = root;

    _ = LoadAsync();
  }

  /// <summary>Reads git and the workflow journal and rebuilds the panel.</summary>
  private async Task LoadAsync()
  {
    _body.Children.Clear();
    CancellationToken ct = CancellationToken.None;

    _body.Children.Add(await SummaryAsync(ct));
    _body.Children.Add(await LastRunAsync(ct));
    _body.Children.Add(await EarlierRunsAsync(ct));
    _status.Text = "Read at " + DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
  }

  /// <summary>The three facts a release is cut on: the branch, the working tree and the
  ///     version the next tag will carry.</summary>
  private async Task<Control> SummaryAsync(CancellationToken ct)
  {
    Result<GitRepositorySnapshot> snapshot = await _context.Git.GetSnapshotAsync(
        _context.WorkspaceRoot, ct);
    string branch = snapshot.IsSuccess ? snapshot.Value!.Branch : "unknown";
    int changed = snapshot.IsSuccess
        ? snapshot.Value!.Staged.Count + snapshot.Value!.Unstaged.Count
            + snapshot.Value!.Untracked.Count + snapshot.Value!.Conflicted.Count
        : 0;

    Result<byte[]> version = await _context.Files.ReadBytesAsync(
        System.IO.Path.Combine(_context.WorkspaceRoot, "VERSION"), ct);
    string versionText = version.IsSuccess
        ? System.Text.Encoding.UTF8.GetString(version.Value!).Trim()
        : "-";

    Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 12 };
    grid.Children.Add(Stat(0, LucideIconKind.GitBranch, "Branch", branch));
    grid.Children.Add(Stat(1, LucideIconKind.FileDiff, "Changed files",
        changed.ToString(CultureInfo.InvariantCulture)));
    grid.Children.Add(Stat(2, LucideIconKind.Tag, "Next tag", "v" + versionText));
    return grid;
  }

  /// <summary>One summary tile.</summary>
  private static Control Stat(int column, LucideIconKind icon, string label, string value)
  {
    StackPanel heading = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    heading.Children.Add(new LucideIcon { Kind = icon, Size = 12, Opacity = 0.6 });
    heading.Children.Add(new TextBlock { Text = label, FontSize = 11, Opacity = 0.6 });

    StackPanel panel = new() { Spacing = 4 };
    panel.Children.Add(heading);
    panel.Children.Add(new TextBlock { Text = value, FontSize = 15, FontWeight = FontWeight.SemiBold });

    Border border = new()
    {
      Padding = new Thickness(12, 10, 12, 10),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Edge,
      Background = Fill,
      Child = panel,
    };
    Grid.SetColumn(border, column);
    return border;
  }

  /// <summary>The newest run of this workspace's release workflow, step by step.</summary>
  private async Task<Control> LastRunAsync(CancellationToken ct)
  {
    StackPanel panel = new() { Spacing = 8 };
    panel.Children.Add(Section("Last run"));

    WorkflowRun? run = await NewestRunAsync(ct);
    if (run is null)
    {
      panel.Children.Add(new TextBlock { Text = "No runs yet.", FontSize = 12, Opacity = 0.6 });
      return panel;
    }

    Result<WorkflowJournal> journal = await _context.Workflows.ReadJournalAsync(run.Id, ct);
    if (!journal.IsSuccess)
    {
      panel.Children.Add(new TextBlock { Text = journal.Error!.Message, FontSize = 12, Opacity = 0.6 });
      return panel;
    }

    foreach (WorkflowStepState step in journal.Value!.Steps)
    {
      panel.Children.Add(StepRow(step));
    }

    return panel;
  }

  /// <summary>One recorded call: its status, its id and what it produced.</summary>
  private static Control StepRow(WorkflowStepState step)
  {
    bool ok = step.Status == WorkflowNodeStatus.Succeeded;
    StackPanel line = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    line.Children.Add(new LucideIcon
    {
      Kind = ok ? LucideIconKind.CircleCheck : LucideIconKind.CircleExclamationPoint,
      Size = 13,
      Foreground = ok ? Good : Bad,
      VerticalAlignment = VerticalAlignment.Center,
    });
    line.Children.Add(new TextBlock
    {
      Text = step.StepId,
      FontSize = 12,
      FontWeight = FontWeight.SemiBold,
      VerticalAlignment = VerticalAlignment.Center,
    });
    line.Children.Add(new TextBlock
    {
      Text = step.Detail ?? string.Empty,
      FontSize = 12,
      Opacity = 0.6,
      VerticalAlignment = VerticalAlignment.Center,
      TextTrimming = TextTrimming.CharacterEllipsis,
    });
    return line;
  }

  /// <summary>The runs before the newest one, one line each.</summary>
  private async Task<Control> EarlierRunsAsync(CancellationToken ct)
  {
    StackPanel panel = new() { Spacing = 6 };
    panel.Children.Add(Section("Earlier runs"));

    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, ct);
    if (!catalog.IsSuccess || catalog.Value!.Workflows.Count == 0)
    {
      panel.Children.Add(new TextBlock { Text = "No workflow defined.", FontSize = 12, Opacity = 0.6 });
      return panel;
    }

    WorkflowDefinition workflow = catalog.Value!.Workflows[0];
    Result<IReadOnlyList<WorkflowRun>> runs = await _context.Workflows.ListRunsAsync(workflow.Id, ct);
    if (!runs.IsSuccess)
    {
      return panel;
    }

    foreach (WorkflowRun run in runs.Value!.OrderByDescending(item => item.Id).Skip(1).Take(4))
    {
      panel.Children.Add(new TextBlock
      {
        Text = "#" + run.Id.ToString(CultureInfo.InvariantCulture) + "  "
            + WorkflowRunStatuses.Word(run.Status) + "  "
            + (run.StartedAt?.ToString("d MMM HH:mm", CultureInfo.InvariantCulture) ?? "-"),
        FontSize = 12,
        Opacity = 0.7,
      });
    }

    return panel;
  }

  private async Task<WorkflowRun?> NewestRunAsync(CancellationToken ct)
  {
    Result<WorkflowCatalog> catalog = await _context.Workflows.ListAsync(null, ct);
    if (!catalog.IsSuccess || catalog.Value!.Workflows.Count == 0)
    {
      return null;
    }

    Result<IReadOnlyList<WorkflowRun>> runs = await _context.Workflows.ListRunsAsync(
        catalog.Value!.Workflows[0].Id, ct);
    return runs.IsSuccess ? runs.Value!.OrderByDescending(run => run.Id).FirstOrDefault() : null;
  }

  private static TextBlock Section(string text) => new()
  {
    Text = text,
    FontSize = 11,
    FontWeight = FontWeight.SemiBold,
    Opacity = 0.55,
  };

  /// <summary>One turn in a background session, then the file it wrote.</summary>
  private async Task CutReleaseAsync()
  {
    _cut.IsEnabled = false;
    _status.Text = "Cutting the release\u2026";
    try
    {
      Result<WorkspaceUiAgentOutcome> outcome = await _context.AgentTurns.RunAsync(
          new WorkspaceUiAgentTurn("Cut the release: write the changelog and tag the commit."));
      bool cut = outcome.IsSuccess && outcome.Value!.Succeeded;
      _status.Text = cut
          ? "Release cut."
          : outcome.IsSuccess
              ? outcome.Value!.Report ?? "The turn did not succeed."
              : outcome.Error!.Message;
      if (cut)
      {
        await _context.Navigation.OpenFileAsync(
            System.IO.Path.Combine(_context.WorkspaceRoot, "CHANGELOG.md"));
      }
    }
    finally
    {
      _cut.IsEnabled = true;
      await LoadAsync();
    }
  }
}
