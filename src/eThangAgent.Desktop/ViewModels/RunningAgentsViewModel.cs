using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.AgentDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The Running Agents view: every live agent in this window, with the three acts the
///     user can take on one - open it in a cell, move it to the background, or stop it.
///     <para>THE LIST FOLLOWS THE SHELL, IT DOES NOT POLL: the shell refreshes its activity
///     counts whenever an agent starts or stops, and this view re-reads the list on that
///     signal.</para></summary>
internal sealed partial class RunningAgentsViewModel : ObservableObject, IDisposable
{
  private readonly MainViewModel _shell;
  private bool _disposed;

  /// <summary>Builds the view over the shell and reads the live agents once.</summary>
  /// <param name="shell">The window whose agents this view lists.</param>
  public RunningAgentsViewModel(MainViewModel shell)
  {
    _shell = shell ?? throw new ArgumentNullException(nameof(shell));
    _shell.Activity.PropertyChanged += OnActivityChanged;
    Refresh();
  }

  /// <summary>The live agents, in the order the shell lists them.</summary>
  public ObservableCollection<RunningAgentRow> Agents { get; } = [];

  /// <summary>Whether no agent is live right now.</summary>
  public bool IsEmpty => Agents.Count == 0;

  /// <summary>What the last act reported when it was refused, or null when nothing was.
  ///     </summary>
  [ObservableProperty]
  public partial string? Notice { get; private set; }

  /// <summary>Whether a notice is showing.</summary>
  public bool HasNotice => !string.IsNullOrEmpty(Notice);

  partial void OnNoticeChanged(string? value) => OnPropertyChanged(nameof(HasNotice));

  /// <summary>Raised when an agent was opened in a cell, so the window can bring the main
  ///     window forward to show it.</summary>
  public event EventHandler? CellOpened;

  /// <summary>Re-reads the shell's live agents and reconciles the rows with them.</summary>
  public void Refresh()
  {
    if (_disposed)
    {
      return;
    }

    IReadOnlyList<RunningAgent> live = _shell.RunningAgents();
    for (int index = Agents.Count - 1; index >= 0; index--)
    {
      RunningAgentRow row = Agents[index];
      if (!live.Any(agent => agent.Id == row.Id && agent.InCell == row.InCell))
      {
        Agents.RemoveAt(index);
        row.Dispose();
      }
    }

    foreach (RunningAgent agent in live)
    {
      if (Agents.Any(row => row.Id == agent.Id && row.InCell == agent.InCell))
      {
        continue;
      }

      Agents.Add(new RunningAgentRow(agent, this));
    }

    OnPropertyChanged(nameof(IsEmpty));
  }

  /// <summary>Shows one agent in a cell and brings the main window forward.</summary>
  /// <param name="agentId">The agent to show.</param>
  internal async Task OpenInCellAsync(AgentId agentId)
  {
    SharedKernel.Result<AgentCellViewModel> opened = await _shell.OpenAgentInCellAsync(agentId)
        .ConfigureAwait(true);
    Notice = opened.IsSuccess ? null : opened.Error.Message;
    if (opened.IsSuccess)
    {
      CellOpened?.Invoke(this, EventArgs.Empty);
    }

    Refresh();
  }

  /// <summary>Moves one agent's card to the background.</summary>
  /// <param name="agentId">The agent to move.</param>
  internal void MoveToBackground(AgentId agentId)
  {
    SharedKernel.Result<AgentId> moved = _shell.MoveAgentToBackground(agentId);
    Notice = moved.IsSuccess ? null : moved.Error.Message;
    Refresh();
  }

  /// <summary>Force-stops one agent.</summary>
  /// <param name="agentId">The agent to stop.</param>
  internal void Stop(AgentId agentId)
  {
    SharedKernel.Result<AgentId> stopped = _shell.StopAgent(agentId);
    Notice = stopped.IsSuccess ? null : stopped.Error.Message;
    Refresh();
  }

  /// <summary>Re-reads the list when the shell's activity counts move.</summary>
  private void OnActivityChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

  /// <summary>Stops following the shell.</summary>
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _shell.Activity.PropertyChanged -= OnActivityChanged;
    foreach (RunningAgentRow row in Agents)
    {
      row.Dispose();
    }

    Agents.Clear();
  }
}

/// <summary>One agent in the Running Agents view: its caption, what it is doing, and the
///     acts offered on it.</summary>
internal sealed partial class RunningAgentRow : ObservableObject, IDisposable
{
  private readonly RunningAgentsViewModel _owner;
  private readonly AgentSessionViewModel _viewModel;
  private bool _disposed;

  /// <summary>Builds the row over one live agent.</summary>
  /// <param name="agent">The agent the row shows.</param>
  /// <param name="owner">The view the row belongs to.</param>
  public RunningAgentRow(RunningAgent agent, RunningAgentsViewModel owner)
  {
    ArgumentNullException.ThrowIfNull(agent);
    _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    Id = agent.Id;
    Title = agent.Title;
    InCell = agent.InCell;
    _viewModel = agent.ViewModel;
    _viewModel.PropertyChanged += OnSessionChanged;
    _viewModel.Status.PropertyChanged += OnStatusChanged;
    OpenInCellCommand = new AsyncRelayCommand(() => _owner.OpenInCellAsync(Id));
    MoveToBackgroundCommand = new RelayCommand(() => _owner.MoveToBackground(Id));
    StopCommand = new RelayCommand(() => _owner.Stop(Id));
  }

  /// <summary>The agent's id.</summary>
  public AgentId Id { get; }

  /// <summary>The caption the agent shows.</summary>
  public string Title { get; }

  /// <summary>Whether the agent is shown in a cell.</summary>
  public bool InCell { get; }

  /// <summary>The agent's id, shortened for the row's detail line.</summary>
  public string IdText => Id.ToString()[..8];

  /// <summary>Where the user sees this agent: in a cell, or in the background.</summary>
  public string LocationText => InCell ? "in a cell" : "background";

  /// <summary>The model serving this agent.</summary>
  public string ModelId => _viewModel.Status.ModelId;

  /// <summary>The row's detail line: the short id, the model, and where the agent is shown.
  ///     </summary>
  public string Detail => $"{IdText} \u00B7 {ModelId} \u00B7 {LocationText}";

  /// <summary>What the agent is doing right now.</summary>
  public string StateText => _viewModel.IsBusy ? PhaseWord(_viewModel.Status.Phase) : "idle";

  /// <summary>The word the row shows for a working agent's phase.</summary>
  /// <param name="phase">The turn's phase.</param>
  private static string PhaseWord(TurnPhase phase) => phase switch
  {
    TurnPhase.Ready => "working",
    TurnPhase.Thinking => "thinking",
    TurnPhase.Streaming => "streaming",
    _ => "working",
  };

  /// <summary>Whether the row offers opening the agent in a cell.</summary>
  public bool CanOpenInCell => !InCell;

  /// <summary>Whether the row offers moving the agent to the background.</summary>
  public bool CanMoveToBackground => InCell;

  /// <summary>Whether the row offers stopping the agent: only a working agent can be stopped.
  ///     </summary>
  public bool CanStop => _viewModel.IsBusy;

  /// <summary>Shows the agent in a cell of its tab.</summary>
  public IAsyncRelayCommand OpenInCellCommand { get; }

  /// <summary>Moves the agent's card to the background.</summary>
  public IRelayCommand MoveToBackgroundCommand { get; }

  /// <summary>Force-stops the agent.</summary>
  public IRelayCommand StopCommand { get; }

  /// <summary>Re-raises the row's own reading when the agent's turn moves.</summary>
  private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(AgentSessionViewModel.IsBusy))
    {
      OnPropertyChanged(nameof(StateText));
      OnPropertyChanged(nameof(CanStop));
    }
  }

  /// <summary>Re-raises the row's own reading when the model or the phase moves.</summary>
  private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(StatusViewModel.ModelId))
    {
      OnPropertyChanged(nameof(ModelId));
      OnPropertyChanged(nameof(Detail));
    }

    if (e.PropertyName == nameof(StatusViewModel.Phase))
    {
      OnPropertyChanged(nameof(StateText));
    }
  }

  /// <summary>Stops following the agent.</summary>
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _viewModel.PropertyChanged -= OnSessionChanged;
    _viewModel.Status.PropertyChanged -= OnStatusChanged;
  }
}
