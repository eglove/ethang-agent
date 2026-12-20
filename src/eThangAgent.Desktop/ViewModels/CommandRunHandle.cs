using System.ComponentModel;
using Avalonia.Media;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Mutable state of one ! command's output card: the lines the process has written so
///     far, how the run ended, and the status line and brush the card header shows.
///     <para>THE CARD BINDS TO THIS HANDLE rather than to the transcript entry record, so a line
///     arriving replaces nothing in the entries collection: the card's Expander is not rebuilt
///     while the output streams, and the header and body update in place through
///     <see cref="PropertyChanged"/>.</para>
///     <para>THE DISPLAY IS A BOUNDED TAIL. Lines past <c>tailLines</c> scroll off the top and
///     <see cref="Truncated"/> says so; the full output lives in the command run record.</para>
///     </summary>
internal sealed class CommandRunHandle : INotifyPropertyChanged
{
  private readonly Queue<string> _lines = [];
  private readonly int _tailLines;
  private string? _failure;

  /// <param name="tailLines">How many trailing lines the card keeps on screen.</param>
  public CommandRunHandle(int tailLines)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(tailLines, 1);
    _tailLines = tailLines;
  }

  /// <summary>True until the run ends, however it ends.</summary>
  public bool Running { get; private set; } = true;

  /// <summary>The stored run's id, known once the run is recorded.</summary>
  public int RunId { get; private set; }

  /// <summary>The command's exit code, known once the run ends.</summary>
  public int ExitCode { get; private set; }

  /// <summary>Whether the run's budget expired and the output is partial.</summary>
  public bool TimedOut { get; private set; }

  /// <summary>Whether more lines arrived than the card keeps on screen.</summary>
  public bool Truncated { get; private set; }

  /// <summary>The output the card shows: the trailing lines, or the placeholder when a finished
  ///     run produced none.</summary>
  public string OutputDisplay => _lines.Count > 0
      ? string.Join(Environment.NewLine, _lines)
      : EmptyOutput;

  /// <summary>What an output-less card shows: nothing while the run is going, and the
  ///     placeholder once it has ended.</summary>
  private string EmptyOutput => Running ? string.Empty : "(no output)";

  /// <summary>The header's status: that the command is running, how it ended, or why it could
  ///     not run at all.</summary>
  public string StatusLine => _failure is { } failure ? $"failed — {failure}" : OutcomeLine;

  /// <summary>The status of a command that ran: in flight, or how it ended.</summary>
  private string OutcomeLine => Running ? "running…" : EndedLine;

  /// <summary>How a finished run ended: its stored id and exit code, or its timeout.</summary>
  private string EndedLine => TimedOut
      ? $"id {RunId} — TIMED OUT (partial output captured)"
      : $"id {RunId} — exit code {ExitCode}";

  /// <summary>The status line's colour: red for a failed, timed-out, or nonzero run; grey
  ///     otherwise.</summary>
  public IBrush StatusBrush => _failure is not null || TimedOut || (!Running && ExitCode != 0)
      ? Brushes.IndianRed
      : Brushes.Gray;

  public event PropertyChangedEventHandler? PropertyChanged;

  /// <summary>Adds one output line the process just wrote, dropping the oldest line when the
  ///     card is already holding its full tail.</summary>
  /// <param name="line">The line, without its terminator.</param>
  public void AppendLine(string line)
  {
    ArgumentNullException.ThrowIfNull(line);
    if (_lines.Count == _tailLines)
    {
      _ = _lines.Dequeue();
      Truncated = true;
    }

    _lines.Enqueue(line);
    Raise();
  }

  /// <summary>Ends the card with the recorded run: its id, exit code, timeout flag, and — when
  ///     nothing streamed — the output the run captured.</summary>
  /// <param name="run">The stored run.</param>
  public void Complete(CommandRun run)
  {
    ArgumentNullException.ThrowIfNull(run);
    if (_lines.Count == 0)
    {
      SeedFrom(run.Output);
    }

    RunId = run.Id;
    ExitCode = run.ExitCode;
    TimedOut = run.TimedOut;
    Running = false;
    Raise();
  }

  /// <summary>Ends the card when the command could not run at all: the card states the reason
  ///     and keeps whatever output arrived before the failure.</summary>
  /// <param name="message">The failure's message.</param>
  public void Fail(string message)
  {
    ArgumentNullException.ThrowIfNull(message);
    _failure = message;
    Running = false;
    Raise();
  }

  /// <summary>Fills the card from a run's captured output, keeping its trailing lines.</summary>
  /// <param name="output">The run's full output.</param>
  private void SeedFrom(string output)
  {
    if (string.IsNullOrEmpty(output))
    {
      return;
    }

    string[] lines = output.Replace("\r\n", "\n", StringComparison.Ordinal)
        .TrimEnd('\n')
        .Split('\n');
    int start = Math.Max(0, lines.Length - _tailLines);
    Truncated = start > 0;
    for (int i = start; i < lines.Length; i++)
    {
      _lines.Enqueue(lines[i]);
    }
  }

  private void Raise()
  {
    PropertyChangedEventHandler? handlers = PropertyChanged;
    if (handlers is null)
    {
      return;
    }

    handlers(this, new PropertyChangedEventArgs(nameof(OutputDisplay)));
    handlers(this, new PropertyChangedEventArgs(nameof(StatusLine)));
    handlers(this, new PropertyChangedEventArgs(nameof(StatusBrush)));
    handlers(this, new PropertyChangedEventArgs(nameof(Running)));
    handlers(this, new PropertyChangedEventArgs(nameof(Truncated)));
  }
}
