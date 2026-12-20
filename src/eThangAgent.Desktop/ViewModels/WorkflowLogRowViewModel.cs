using System.Globalization;
using eThangAgent.WorkflowDomain;


namespace eThangAgent.Desktop.ViewModels;

/// <summary>One line of a run's log, as the Workflows tab draws it: when it was written, which
///     step it is about, and what happened.
///     <para>THE TIME IS THE RECORD'S OWN, never a clock read at render time: a line written an
///     hour ago happened an hour ago, and a view that stamped it on arrival would report the
///     moment it was looked at rather than the moment it was written.</para>
///     <para>A STEP LINE NAMES THE STEP. The stored kind is the harness's own word for the
///     boundary it recorded - StepStarted, StepSucceeded - and a reader scanning a log needs the
///     name the script gave the step, which is what the label column carries. What happened to
///     it is the line's text.</para>
///     <para>A MESSAGE THE SCRIPT WROTE IS MARKED AS SUCH. The log mixes step boundaries with
///     the script's own progress lines, and a reader scanning it has to be able to tell which is
///     which without reading the text.</para></summary>
internal sealed record WorkflowLogRowViewModel
{
  /// <summary>When the line was written, as a reader reads a clock.</summary>
  public required string Time { get; init; }

  /// <summary>What the line is about, as one word or one name: the step's name for a step
  ///     line, <c>log</c> for a line the script wrote, and empty for a run-level line whose
  ///     text already names the run.</summary>
  public required string Label { get; init; }

  /// <summary>What the line says.</summary>
  public required string Text { get; init; }

  /// <summary>The step the line is about, or null for a run-level line.</summary>
  public string? StepId { get; init; }

  /// <summary>True when the line reports a failure, which the view marks so it does not read
  ///     like an ordinary line.</summary>
  public required bool IsFailure { get; init; }

  /// <summary>True when the script itself wrote the line rather than the harness recording a
  ///     step boundary.</summary>
  public required bool IsMessage { get; init; }

  /// <summary>Draws one stored line.</summary>
  /// <param name="entry">The stored line.</param>
  public static WorkflowLogRowViewModel For(WorkflowRunLogEntry entry)
  {
    ArgumentNullException.ThrowIfNull(entry);
    return new WorkflowLogRowViewModel
    {
      Time = entry.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
      Label = LabelOf(entry),
      Text = TextOf(entry),
      StepId = entry.StepId,
      IsFailure = entry.IsFailure,
      IsMessage = entry.Kind == WorkflowRunLogKind.Message,
    };
  }

  /// <summary>The label column's content: the step's name, or the word that says the line is
  ///     the script's own.</summary>
  /// <param name="entry">The stored line.</param>
  private static string LabelOf(WorkflowRunLogEntry entry) =>
      entry.Kind == WorkflowRunLogKind.Message ? "log" : entry.StepId ?? string.Empty;

  /// <summary>The text column's content: what happened, and the step's own detail when it has
  ///     one. A run-level line and a script message say what they say.</summary>
  /// <param name="entry">The stored line.</param>
  private static string TextOf(WorkflowRunLogEntry entry) =>
      States.TryGetValue(entry.Kind, out string? state) ? Step(entry.Text, state) : entry.Text;

  /// <summary>The word each step boundary says for itself.</summary>
  private static readonly Dictionary<WorkflowRunLogKind, string> States =
      new()
      {
        [WorkflowRunLogKind.StepStarted] = "started",
        [WorkflowRunLogKind.StepSucceeded] = "succeeded",
        [WorkflowRunLogKind.StepFailed] = "failed",
        [WorkflowRunLogKind.StepSkipped] = "skipped",
      };

  /// <summary>One step boundary's text: the state word, followed by the detail the line
  ///     carries.
  ///     <para>A LINE WITH NO DETAIL CARRIES THE PUBLISHER'S OWN PLACEHOLDER - the state word and
  ///     a full stop - so it is recognised and not repeated as if it were a detail.</para>
  ///     </summary>
  /// <param name="detail">The stored text.</param>
  /// <param name="state">The word for what happened.</param>
  private static string Step(string detail, string state)
  {
    string placeholder = state + ".";
    return detail.Length == 0 || string.Equals(detail, placeholder, StringComparison.OrdinalIgnoreCase)
        ? placeholder
        : string.Create(CultureInfo.InvariantCulture, $"{state} \u00B7 {detail}");
  }
}
