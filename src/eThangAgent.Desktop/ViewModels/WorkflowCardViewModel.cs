using System.Globalization;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One workflow in the view's list: its name, its version, and where its newest run
///     stands.</summary>
/// <param name="WorkflowId">The definition id.</param>
/// <param name="Title">The catalog line.</param>
/// <param name="Subtitle">The version, the concurrency limit and the node count.</param>
/// <param name="CorruptReason">Why the row could not be read, or null for a readable one.
///     </param>
internal sealed record WorkflowCardViewModel(int WorkflowId, string Title, string Subtitle,
    string? CorruptReason)
{
  /// <summary>True when this card is a corrupt-row marker rather than a readable workflow.
  ///     </summary>
  public bool IsCorrupt => CorruptReason is not null;

  /// <summary>Renders one definition. The node count comes from the shape the validator read,
  ///     so the list and the graph cannot disagree about how many nodes a workflow declares.
  ///     </summary>
  /// <param name="workflow">The definition.</param>
  /// <param name="nodeCount">How many nodes its document declares.</param>
  public static WorkflowCardViewModel For(WorkflowDefinition workflow, int nodeCount)
  {
    ArgumentNullException.ThrowIfNull(workflow);
    string subtitle = string.Create(CultureInfo.InvariantCulture,
        $"v{workflow.Version} \u00B7 {nodeCount} node(s) \u00B7 {workflow.MaxConcurrency} at a time");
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

/// <summary>One run of the selected workflow, as the view's run list shows it.</summary>
/// <param name="RunId">The run id.</param>
/// <param name="Display">The run's line: its id, status and version.</param>
/// <param name="Status">Where the run stands.</param>
internal sealed record WorkflowRunRowViewModel(int RunId, string Display, WorkflowRunStatus Status)
{
  /// <summary>True while the run can still advance, which the view marks so a settled run and a
  ///     live one do not read alike.</summary>
  public bool IsLive => !WorkflowRunStatuses.IsTerminal(Status);

  /// <summary>Renders one run.</summary>
  /// <param name="run">The run.</param>
  public static WorkflowRunRowViewModel For(WorkflowRun run)
  {
    ArgumentNullException.ThrowIfNull(run);
    return new WorkflowRunRowViewModel(run.Id,
        string.Create(CultureInfo.InvariantCulture,
            $"run #{run.Id} \u00B7 {run.Status} \u00B7 v{run.DefinitionVersion}"),
        run.Status);
  }
}
