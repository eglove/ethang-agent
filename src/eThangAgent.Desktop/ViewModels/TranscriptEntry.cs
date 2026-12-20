using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace eThangAgent.Desktop.ViewModels;

// Controller Ruling R4: entry variants are top-level records in this namespace
// (not nested types) so Avalonia XAML DataTemplates can reference them without
// nested-type syntax. Positional records give init-only properties, enabling
// non-destructive mutation with `with` when a block is extended.

#pragma warning disable S2094 // Deliberate empty base: entry variants are data for DataTemplates.
internal abstract record TranscriptEntry;
#pragma warning restore S2094

/// <summary>One pre-decoded image attached to a tool result (task 20): the bitmap is
/// decoded once in the view-model from the tool-result bytes; the AXAML binds the Image
/// control to it with a bounded height. The entry owns the bitmap's lifetime.</summary>
internal sealed record TranscriptImage : IDisposable
{
  public Bitmap Bitmap { get; }

  public TranscriptImage(byte[] pngBytes)
  {
    using MemoryStream ms = new(pngBytes);
    Bitmap = new Bitmap(ms);
  }



  public void Dispose() => Bitmap.Dispose();
}

/// <summary>One image staged for the next message (issue #20): the decoded bytes plus
///     the sniffed media type and a source label (clipboard.png or the file name).</summary>
internal sealed record PendingImage(string Label, byte[] Bytes, string MediaType);

/// <summary>One user message; images ride beside the text when the user pasted or
///     dropped any (issue #20).
///     <para><see cref="Pending"/> marks a STEERING echo (issue #253 B3): the text was
///     accepted into the inbox but the loop has not drained it yet, so the model has not
///     seen it. A pending entry renders PINNED below the streaming block - the stream is
///     still flowing and the message is not part of it yet - and reflows to its
///     chronological position the moment the loop's drain fact names it. Without this the
///     echo landed in scroll order immediately and read as out of order against the stream,
///     with no signal about when the model would actually see it.</para>
///     <para><see cref="PendingId"/> is the inbox message identity the drain fact names;
///     empty for an ordinary (never pending) user message.</para></summary>
internal sealed record UserMessageEntry(string Text, IReadOnlyList<TranscriptImage>? Images = null,
    IReadOnlyList<string>? ImageLabels = null, bool Pending = false, Guid PendingId = default,
    string? UserMessageId = null) : TranscriptEntry;

internal sealed record AssistantTextEntry(string Text, bool IsOpen) : TranscriptEntry;

internal sealed record ReasoningEntry(string Text, bool IsOpen) : TranscriptEntry;

internal sealed record ToolCallEntry(string Name, string Arguments, ToolElapsedHandle? Elapsed = null) : TranscriptEntry
{
  /// <summary>The elapsed line for logic and tests: the live handle's display
  ///     while the tool runs, empty on restored cards (no handle).</summary>
  public string ElapsedDisplay => Elapsed?.Display ?? "";

  public string Preview => ToolArgsFormatter.Preview(Arguments);

  public string ArgumentsFormatted => ToolArgsFormatter.Indent(Arguments);

  // Exec call shape (grand-plan tool-output contract), derived from the args JSON so
  // live and restored cards render identically. Non-exec (or unparseable) cards keep
  // the legacy name+preview header and JSON body.
  private ExecCallShape? Shape => IsExec
      ? ExecCallShape.TryParse(Arguments)
      : null;

  private bool IsExec => string.Equals(Name, "exec", StringComparison.Ordinal);

  /// <summary>True when this card is an exec call whose args parsed: the header
  ///     becomes [gear][title], the body becomes the fenced program.</summary>
  public bool IsExecCall => Shape is not null;

  /// <summary>Header title: the exec call's required title input, falling back to
  ///     the tool name when a legacy/odd exec card carries none.</summary>
  public string HeaderTitle => Shape?.Title ?? Name;

  /// <summary>The program text fenced as C# for the markdown renderer; null keeps
  ///     the legacy JSON arguments body.</summary>
  public string? ProgramBody => Shape is { } shape ? $"```csharp\n{shape.Program}\n```" : null;

  /// <summary>True when a live elapsed handle backs the header's count-up: the
  ///     header binds straight through this to the handle's Display leaf, so the
  ///     handle's PropertyChanged ticks reach the card without rebuilding the
  ///     entry (the chevron re-animation fix).</summary>
  public bool HasLiveElapsed => Elapsed is not null;

  /// <summary>The exec timeout budget as a duration ("15m"); empty for non-exec
  ///     cards.</summary>
  public string BudgetDisplay => Shape?.BudgetDisplay ?? "";

  /// <summary>True when both the live count-up and a budget render — the
  ///     "/" separator's slot; a bare elapsed or a bare budget shows none.</summary>
  public bool ShowTimeSeparator => HasLiveElapsed && BudgetDisplay.Length > 0;

  /// <summary>Right header slot: live "elapsed / budget" while running, "budget"
  ///     alone on restored cards, bare elapsed for non-exec tools.</summary>
  public string HeaderTimeDisplay => Shape is not { } shape
      ? ElapsedDisplay
      : HeaderTime(Elapsed, shape);

  private static string HeaderTime(ToolElapsedHandle? elapsed, ExecCallShape shape) =>
      elapsed is null ? shape.BudgetDisplay : $"{elapsed.Display} / {shape.BudgetDisplay}";
}

/// <summary>The parsed exec-call arguments the card UI renders from: title (optional
///     on legacy cards), program, and the configured timeout budget.</summary>
internal sealed record ExecCallShape(string? Title, string Program, string BudgetDisplay)
{
  public static ExecCallShape? TryParse(string rawArguments)
  {
    if (string.IsNullOrWhiteSpace(rawArguments))
    {
      return null;
    }

    try
    {
      using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(rawArguments);
      System.Text.Json.JsonElement root = document.RootElement;
      if (root.ValueKind != System.Text.Json.JsonValueKind.Object
          || !root.TryGetProperty("program", out System.Text.Json.JsonElement programEl)
          || programEl.ValueKind != System.Text.Json.JsonValueKind.String
          || !root.TryGetProperty("timeoutSeconds", out System.Text.Json.JsonElement budgetEl)
          || budgetEl.ValueKind != System.Text.Json.JsonValueKind.Number)
      {
        return null;
      }

      string? title = root.TryGetProperty("title", out System.Text.Json.JsonElement titleEl)
          && titleEl.ValueKind == System.Text.Json.JsonValueKind.String
          ? titleEl.GetString()
          : null;
      return new ExecCallShape(title, programEl.GetString()!, ToolElapsed.FormatBudget((int)budgetEl.GetDouble()));
    }
    catch (System.Text.Json.JsonException)
    {
      return null;
    }
  }
}

// ElapsedDisplay carries the tool card's elapsed-time line (empty when unknown, so
// restored transcripts render unchanged): the call card counts up while the tool
// runs, the result card freezes the total; both render it in the card header.
internal sealed record ToolResultEntry(string Name, string Summary, string FullContent, bool IsError, string ElapsedDisplay = "",
    string? Title = null, IReadOnlyList<TranscriptImage>? Images = null) : TranscriptEntry
{
  public IBrush SummaryBrush => IsError ? Brushes.IndianRed : Brushes.Gray;

  /// <summary>Rich card title for the header row; empty when the tool supplied none
  ///     (the name-plus-summary legacy header renders instead).</summary>
  public string HeaderTitle => Title ?? "";


}

internal sealed record NoticeEntry(string Text) : TranscriptEntry;

/// <summary>The one context entry every session opens with (transient, like a
///     notice — it never enters the conversation): workspace and the short
///     session id, shown before any content including on resume.
///     Carries the session's verbatim system prompt (empty when nothing is wired)
///     so the user can expand exactly what the agent receives - nothing hidden.</summary>
internal sealed record BootstrapEntry(string WorkspaceRoot, string SessionId8,
    string SystemPrompt) : TranscriptEntry
{
  public string Summary => $"{WorkspaceRoot} — session {SessionId8}";

  /// <summary>Whether an expander is worth rendering: false keeps the plain
  ///     one-line form (headless stubs, prompts that render empty).</summary>
  public bool HasSystemPrompt => SystemPrompt.Length > 0;
}

/// <summary>A system message the agent loop appended to the conversation mid-turn
///     (nudges, continuation prompts, prune-failure notices). Loop-voice, unlike
///     a transient host notice: it lives in the persisted conversation, and restore
///     maps persisted System messages onto this kind.</summary>
internal sealed record SystemMessageEntry(string Text) : TranscriptEntry;

/// <summary>A ! command the user ran: echoed as typed, before its result lands.
///     Local-only — a command entry never enters the conversation.</summary>
internal sealed record CommandRunEntry(string Command) : TranscriptEntry;

/// <summary>One ! command's output card: the command, and the live handle the card binds to.
///     <para>THE HANDLE CARRIES THE STATE, and the card binds through it, so output streaming in
///     updates the card in place instead of replacing this entry. Every property here reads
///     through to the handle, so a reader of the entry sees the same thing the card shows.</para>
///     <para>Local-only, like the run entry: a command's output never enters the conversation —
///     the model receives the compact system line and reads output through command_output.</para>
///     </summary>
internal sealed record CommandResultEntry(string Command, CommandRunHandle Handle) : TranscriptEntry
{
  public IBrush StatusBrush => Handle.StatusBrush;

  public string OutputDisplay => Handle.OutputDisplay;

  public string StatusLine => Handle.StatusLine;

  public bool Running => Handle.Running;

  public int RunId => Handle.RunId;

  public int ExitCode => Handle.ExitCode;

  public bool TimedOut => Handle.TimedOut;

  public bool Truncated => Handle.Truncated;
}
