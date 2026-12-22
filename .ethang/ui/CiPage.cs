using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkspaceUi.ACL;

/// <summary>The CI page: the repository's runs for the checked-out commit, the newest runs
///     when that commit has none yet, and the jobs of the run that is selected.</summary>
internal sealed class CiPage : UserControl, IPage
{
  private readonly IWorkspaceUiContext _context;
  private readonly StackPanel _content = new() { Spacing = 6 };
  private Ci.Repository? _repository;
  private long? _selectedRun;

  public CiPage(IWorkspaceUiContext context)
  {
    _context = context;
    Content = Ui.Pane(_content);
  }

  /// <inheritdoc />
  public bool Loaded { get; private set; }

  /// <inheritdoc />
  public async Task LoadAsync()
  {
    Loaded = true;
    _content.Children.Clear();
    CancellationToken ct = CancellationToken.None;

    Ci.Answer<Ci.Repository> probe = await Ci.ProbeAsync(_context.WorkspaceRoot, ct);
    if (!probe.IsSuccess)
    {
      _content.Children.Add(Ui.Line(probe.Error!, 0.8));
      return;
    }

    _repository = probe.Value!;
    string? head = null;
    Result<GitRepositorySnapshot> snapshot = await _context.Git.GetSnapshotAsync(
        _context.WorkspaceRoot, ct);
    if (snapshot.IsSuccess)
    {
      head = snapshot.Value!.HeadCommit?.Hash;
    }

    _content.Children.Add(Ui.Line(
        _repository.NameWithOwner + (head is null ? string.Empty : "  -  commit " + Ui.Short(head)),
        0.7, 13));

    IReadOnlyList<Ci.Run> runs = [];
    bool forThisCommit = false;
    if (head is not null)
    {
      Ci.Answer<IReadOnlyList<Ci.Run>> answer = await Ci.ListRunsAsync(
          _context.WorkspaceRoot, _repository.Selector, head, 10, ct);
      if (answer.IsSuccess)
      {
        runs = answer.Value!;
        forThisCommit = runs.Count > 0;
      }
      else
      {
        _content.Children.Add(Ui.Line(answer.Error!, 0.8));
      }
    }

    if (runs.Count == 0)
    {
      Ci.Answer<IReadOnlyList<Ci.Run>> latest = await Ci.ListRunsAsync(
          _context.WorkspaceRoot, _repository.Selector, null, 10, ct);
      if (latest.IsSuccess)
      {
        runs = latest.Value!;
      }
      else
      {
        _content.Children.Add(Ui.Line(latest.Error!, 0.8));
      }
    }

    if (runs.Count == 0)
    {
      _content.Children.Add(Ui.Line("No CI runs yet.", 0.7));
      return;
    }

    if (head is not null && !forThisCommit)
    {
      _content.Children.Add(Ui.Line("no run for " + Ui.Short(head) + "; showing the latest", 0.7));
    }

    Ci.Run? selected = _selectedRun is null ? null : runs.FirstOrDefault(run => run.Id == _selectedRun);
    _selectedRun = (selected ?? runs[0]).Id;

    foreach (Ci.Run run in runs)
    {
      Ci.Run captured = run;
      bool isSelected = captured.Id == _selectedRun;
      _content.Children.Add(Ui.RowButton(
          (isSelected ? ">  " : "    ") + run.WorkflowName + "  -  " + run.Outcome + "  " + Ui.Short(run.HeadSha),
          () =>
          {
            _selectedRun = captured.Id;
            return LoadAsync();
          }));
    }

    Ci.Run shown = runs.First(run => run.Id == _selectedRun);
    _content.Children.Add(Ui.Line(string.Empty, 0.5));
    _content.Children.Add(Ui.Line(shown.WorkflowName + "  -  " + shown.Outcome + "  -  " + shown.Url, 0.8));

    Ci.Answer<IReadOnlyList<Ci.Job>> jobs = await Ci.ListJobsAsync(
        _context.WorkspaceRoot, _repository.Selector, shown.Id, ct);
    if (!jobs.IsSuccess)
    {
      _content.Children.Add(Ui.Line("jobs: " + jobs.Error!, 0.8));
      return;
    }

    foreach (Ci.Job job in jobs.Value!)
    {
      _content.Children.Add(Ui.Line(
          (job.IsFailed ? "failed  " : "ok  ") + job.Name + "  -  " + job.Outcome,
          job.IsFailed ? 1 : 0.85));
    }
  }

  /// <summary>Opens one run's jobs, loading the page if it has not loaded yet.</summary>
  public async Task ShowRunAsync(Ci.Repository repository, Ci.Run run)
  {
    _repository = repository;
    _selectedRun = run.Id;
    await LoadAsync();
  }
}
