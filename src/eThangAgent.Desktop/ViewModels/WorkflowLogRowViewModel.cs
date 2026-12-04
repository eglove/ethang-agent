using System.Globalization;
using eThangAgent.WorkflowDomain;


namespace eThangAgent.Desktop.ViewModels;

/// <summary>One line of a run's log, as the Workflows tab draws it: when it was written, what kind
///     of line it is, and what it says.
///     <para>THE TIME IS THE RECORD'S OWN, never a clock read at render time: a line written an
///     hour ago happened an hour ago, and a view that stamped it on arrival would report the
///     moment it was looked at rather than the moment it was written.</para>
///     <para>A MESSAGE THE SCRIPT WROTE IS MARKED AS SUCH. The log mixes step boundaries with the
///     script's own progress lines, and a reader scanning it has to be able to tell which is
///     which without reading the text.</para></summary>
internal sealed record WorkflowLogRowViewModel
{
  /// <summary>When the line was written, as a reader reads a clock.</summary>
  public required string Time { get; init; }

  /// <summary>The line's kind, as one word.</summary>
  public required string Kind { get; init; }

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
      Kind = entry.Kind.ToString(),
      Text = entry.Text,
      StepId = entry.StepId,
      IsFailure = entry.IsFailure,
      IsMessage = entry.Kind == WorkflowRunLogKind.Message,
    };
  }
}
