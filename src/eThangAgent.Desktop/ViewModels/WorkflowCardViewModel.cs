using System.Globalization;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One workflow in the view's list: its name, its version, and where its newest run
///     stands.</summary>
/// <param name="WorkflowId">The definition id.</param>
/// <param name="Title">The catalog line.</param>
/// <param name="Subtitle">The version and the concurrency limit.</param>
/// <param name="CorruptReason">Why the row could not be read, or null for a readable one.
///     </param>
internal sealed record WorkflowCardViewModel(int WorkflowId, string Title, string Subtitle,
    string? CorruptReason)
{
  /// <summary>True when this card is a corrupt-row marker rather than a readable workflow.
  ///     </summary>
  public bool IsCorrupt => CorruptReason is not null;

  /// <summary>True for the card whose workflow the view has open.</summary>
  public bool IsSelected { get; init; }

  /// <summary>Renders one definition.
  ///     <para>NO STEP COUNT IS SHOWN. A script declares no node list - its steps are whatever its
  ///     calls produce - so a count here would be a number nobody computed.</para></summary>
  /// <param name="workflow">The definition.</param>
  public static WorkflowCardViewModel For(WorkflowDefinition workflow)
  {
    ArgumentNullException.ThrowIfNull(workflow);
    // A DEFINITION THAT STATES NO CEILING SAYS SO. Rendering it as '1 at a time' would describe
    // a limit nobody declared, and a reader comparing two workflows could not tell them apart.
    string limit = workflow.HasConcurrencyLimit
        ? string.Create(CultureInfo.InvariantCulture, $"{workflow.MaxConcurrency} at a time")
        : "no concurrency limit";
    string subtitle = string.Create(CultureInfo.InvariantCulture,
        $"v{workflow.Version} \u00B7 {limit}");
    return new WorkflowCardViewModel(workflow.Id,
        string.Create(CultureInfo.InvariantCulture, $"#{workflow.Id} \u00B7 {workflow.Name}"),
        subtitle, CorruptReason: null);
  }

  /// <summary>Renders a row the store could not materialize, naming why rather than blanking the
  ///     list.</summary>
  /// <param name="row">The corrupt row.</param>
  public static WorkflowCardViewModel Corrupt(CorruptWorkflowRow row)
  {
    ArgumentNullException.ThrowIfNull(row);
    return new WorkflowCardViewModel(row.WorkflowId,
        string.Create(CultureInfo.InvariantCulture, $"#{row.WorkflowId}"),
        "unreadable workflow row", row.Reason);
  }
}

/// <summary>One script a configured directory holds, as the view's list shows it: where it is,
///     what it calls itself, which directory it came from, and what its last run did.
///     <para>A SCRIPT THAT DOES NOT COMPILE IS LISTED, not omitted: the file that cannot run is
///     the one its author needs to find, and the first compiler error is what tells them why.
///     </para></summary>
/// <param name="Path">The absolute file path.</param>
/// <param name="Name">The name the script's header declares.</param>
/// <param name="Title">The catalog line.</param>
/// <param name="Subtitle">The origin and what the last run did.</param>
/// <param name="CompileError">The first compiler error, or null when it compiles.</param>
internal sealed record WorkflowScriptRowViewModel(string Path, string Name, string Title,
    string Subtitle, string? CompileError)
{
  /// <summary>True when the script does not compile, which the view marks so a broken file does
  ///     not read like a runnable one.</summary>
  public bool IsBroken => CompileError is not null;

  /// <summary>Renders one catalog entry.</summary>
  /// <param name="script">The entry.</param>
  public static WorkflowScriptRowViewModel For(WorkflowScriptEntry script)
  {
    ArgumentNullException.ThrowIfNull(script);
    string origin = script.Scope == WorkflowDirectoryScope.Global ? "global" : "workspace";
    return new WorkflowScriptRowViewModel(script.Path, script.Name, script.Name,
        string.Create(CultureInfo.InvariantCulture, $"{origin} \u00B7 {script.RunState}"),
        script.CompileError);
  }
}

/// <summary>One run of the selected workflow, as the view's run list shows it.</summary>
/// <param name="RunId">The run id.</param>
/// <param name="Display">The run's line: its id, status and version.</param>
/// <param name="Status">Where the run stands.</param>
/// <param name="IsBeingDriven">Whether this process is advancing the run right now.</param>
internal sealed record WorkflowRunRowViewModel(int RunId, string Display, WorkflowRunStatus Status,
    bool IsBeingDriven)
{
  /// <summary>True for the run the graph is drawing.</summary>
  public bool IsSelected { get; init; }

  /// <summary>True while something is advancing the run, which the view marks so a run in flight
  ///     and one nothing is driving do not read alike.
  ///     <para>IT IS LIVENESS, NOT STATUS. A run left Running by a closed app holds the same status
  ///     as one being driven, and nothing continues the first on its own - so a reader who could
  ///     not tell them apart would wait for work that is never coming.</para></summary>
  public bool IsLive => IsBeingDriven;

  /// <summary>Renders one run.</summary>
  /// <param name="run">The run.</param>
  /// <param name="isBeingDriven">Whether this process is advancing it.</param>
  public static WorkflowRunRowViewModel For(WorkflowRun run, bool isBeingDriven)
  {
    ArgumentNullException.ThrowIfNull(run);
    return new WorkflowRunRowViewModel(run.Id,
        string.Create(CultureInfo.InvariantCulture,
            $"run #{run.Id} \u00B7 {WorkflowRunStatuses.Word(run.Status)} \u00B7 v{run.DefinitionVersion}"),
        run.Status, isBeingDriven);
  }
}
