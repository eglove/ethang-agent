using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>What the workspace is doing right now: the agents working and the workflow runs
///     being driven.</summary>
/// <param name="Agents">How many agents are working.</param>
/// <param name="Workflows">How many workflow runs this process is driving.</param>
internal readonly record struct WorkspaceActivityCounts(int Agents, int Workflows);

/// <summary>The rail's progress indicator: one reading of everything running in this workspace,
///     whatever started it.
///     <para>THE COUNTS ARE READ, NEVER ACCUMULATED. Every refresh asks for the current numbers,
///     so an end that was never announced cannot leave the indicator counting work that is no
///     longer there.</para>
///     <para>NOTHING HERE POLLS. The shell refreshes it at the moments work starts and stops -
///     a cell's turn moving, a workflow fact arriving - so an idle window costs nothing and a
///     running one costs one read per change.</para></summary>
internal sealed partial class WorkspaceActivityViewModel : ObservableObject
{
  private readonly Func<WorkspaceActivityCounts> _read;
  private readonly Action<Action> _marshal;

  /// <summary>Builds the indicator over the shell's counts.</summary>
  /// <param name="read">Reads the current counts. Called on the UI thread.</param>
  /// <param name="marshal">Runs a mutation on the UI thread.</param>
  internal WorkspaceActivityViewModel(Func<WorkspaceActivityCounts> read, Action<Action> marshal)
  {
    _read = read ?? throw new ArgumentNullException(nameof(read));
    _marshal = marshal ?? throw new ArgumentNullException(nameof(marshal));
  }

  /// <summary>How many agents are working right now.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsRunning))]
  [NotifyPropertyChangedFor(nameof(HasAgents))]
  [NotifyPropertyChangedFor(nameof(Tooltip))]
  public partial int AgentsRunning { get; private set; }

  /// <summary>How many workflow runs this process is driving right now.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsRunning))]
  [NotifyPropertyChangedFor(nameof(HasWorkflows))]
  [NotifyPropertyChangedFor(nameof(Tooltip))]
  public partial int WorkflowsRunning { get; private set; }

  /// <summary>Whether anything at all is running: what turns the indicator colored and
  ///     turning.</summary>
  public bool IsRunning => AgentsRunning > 0 || WorkflowsRunning > 0;

  /// <summary>Whether any agent is working: the indicator draws its agent arc.</summary>
  public bool HasAgents => AgentsRunning > 0;

  /// <summary>Whether any workflow run is being driven: the indicator draws its workflow arc.
  ///     </summary>
  public bool HasWorkflows => WorkflowsRunning > 0;

  /// <summary>What the indicator says on hover: what is running, or that nothing is.</summary>
  public string Tooltip => (AgentsRunning, WorkflowsRunning) switch
  {
    (0, 0) => "Nothing running in this workspace",
    (var agents, 0) => Counted(agents, "agent") + " running",
    (0, var workflows) => Counted(workflows, "workflow") + " running",
    (var agents, var workflows) => Counted(agents, "agent") + " running \u00B7 "
        + Counted(workflows, "workflow") + " running",
  };

  private static string Counted(int count, string noun) => string.Create(CultureInfo.InvariantCulture,
      $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

  /// <summary>Re-reads the counts and shows them.</summary>
  public void Refresh() => _marshal(Apply);

  /// <summary>Applies the current counts, on the UI thread.</summary>
  private void Apply()
  {
    WorkspaceActivityCounts counts = _read();
    AgentsRunning = counts.Agents;
    WorkflowsRunning = counts.Workflows;
  }
}
