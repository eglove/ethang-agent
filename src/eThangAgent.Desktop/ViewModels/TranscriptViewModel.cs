using System.Collections.ObjectModel;
using System.Diagnostics;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>
/// Holds rendered transcript entries and applies stream events with the same
/// semantics as the terminal DrainStream: deltas extend the open block; iteration end
/// (or any non-stream event) closes it so the next delta opens a fresh entry. Tool cards
/// time their tools here: AddToolCall stamps the running call card at zero,
/// TickToolElapsed advances it, AddToolResult freezes the total onto the result card.
/// All methods run on the UI thread — callers marshal (Task 9 bridge).
/// </summary>
internal sealed class TranscriptViewModel(Func<double>? secondsClock = null,
    Func<string, Result<StoredImageContent>>? storedImageResolver = null)
{
  // Seconds source for the running tool's elapsed timing; injectable so tests
  // drive it deterministically instead of sleeping.
  private readonly Func<double>? _injectedClock = secondsClock;

  // Reads a stored image's bytes back from disk. Null = no image store was wired (a bare
  // transcript in a test), and a stored image renders as a notice naming its path.
  private readonly Func<string, Result<StoredImageContent>>? _storedImageResolver = storedImageResolver;

  // The one running tool's timing state (tools execute sequentially, one at a
  // time); null when no tool is running or a turn ended mid-tool.
  private (int Index, double StartSeconds, ToolElapsedHandle Elapsed)? _runningTool;

  // Index of the extendable AssistantTextEntry / ReasoningEntry, else -1.
  private int _openIndex = -1;

  // Normalizer feeding the open ReasoningEntry: providers emit reasoning as tiny
  // fragments full of hard wraps and blank-line floods that must not reach the UI raw.
  private StreamedTextNormalizer? _openReasoning;

  public ObservableCollection<TranscriptEntry> Entries { get; } = [];

  /// <summary>Sticky auto-scroll state for this transcript. Lives on the
  ///     view-model (not the view) so a rebuilt AgentView - the tab switch path -
  ///     inherits the sticky state and last reading offset.</summary>
  public TranscriptScrollController Scroll { get; } = new();

  /// <summary>The assistant text currently rendered, blocks joined in order. A READ
  ///     surface for tests and diagnostics: it never mutates the transcript, and it
  ///     reports exactly what the user sees, so a test asserting on it asserts on the
  ///     rendered surface rather than on an internal accumulator.</summary>
  public string AssistantText => string.Concat(Entries.OfType<AssistantTextEntry>().Select(e => e.Text));

  /// <summary>Every notice text currently rendered, in order. Same read-surface
  ///     contract as <see cref="AssistantText"/>.</summary>
  public IReadOnlyList<string> Notices() => [.. Entries.OfType<NoticeEntry>().Select(e => e.Text)];

  public void AddUser(string text, IReadOnlyList<TranscriptImage>? images = null,
      IReadOnlyList<string>? imageLabels = null, string? userMessageId = null)
  {
    CloseOpen();
    Entries.Add(new UserMessageEntry(text, images, imageLabels, UserMessageId: userMessageId));
  }

  /// <summary>Echoes one ACCEPTED steering message (issue #253 B3) and pins it below the
  ///     streaming block until the loop drains it.
  ///     <para>PINNED means: the entry stays the LAST entry while the stream keeps growing,
  ///     so it renders below the text still flowing in, and it carries
  ///     <see cref="UserMessageEntry.Pending"/> so the view can show that the model has not
  ///     seen it yet. <see cref="MarkDrained"/> releases it — the loop's own drain fact names
  ///     the message, which is the only honest signal for when the model actually saw it.</para>
  ///     <para>Why a pin rather than a plain append: appending immediately puts the echo in
  ///     scroll order ahead of the stream that is still arriving, which reads as out of order
  ///     and gives the user no idea when their text lands.</para></summary>
  public void AddPendingUser(string text, Guid pendingId)
  {
    ArgumentNullException.ThrowIfNull(text);
    CloseOpen();
    Entries.Add(new UserMessageEntry(text, Pending: true, PendingId: pendingId));
  }

  /// <summary>Releases the pinned steering echo whose id a fact named (issue #253 B3): it stops
  ///     being pending and stops being pinned, so later stream text flows below it and it reads
  ///     at its true chronological position. Idempotent; an id no entry carries is ignored.
  ///     <para>TWO FACTS MEAN THE SAME THING HERE (issue #330): the loop's drain fact says the
  ///     model has the message, and the store copy arriving says the message is now the record.
  ///     Either way the echo is no longer waiting on anything, so one release serves both.
  ///     </para>
  ///     <para>RELEASED BY IDENTITY, NEVER BY TEXT (issue #330 review F2): two messages with the
  ///     same text are two entries, and releasing by text would unpin whichever came first -
  ///     leaving the other pinned forever. <see cref="UserMessageEntry.PendingId"/> is the
  ///     identity the submit minted for exactly this entry.</para></summary>
  /// <param name="pendingId">The identity the echo was rendered under.</param>
  public void MarkDrained(Guid pendingId)
  {
    if (pendingId == Guid.Empty)
    {
      return;
    }

    for (int i = 0; i < Entries.Count; i++)
    {
      if (Entries[i] is UserMessageEntry { Pending: true } entry && entry.PendingId == pendingId)
      {
        Entries[i] = entry with { Pending = false };
        return;
      }
    }
  }

  /// <summary>Removes the pinned echo rendered under <paramref name="pendingId"/> (issue #330):
  ///     the host refused the message, so nothing was queued and the entry must not stay.
  ///     <para>ONLY A PENDING ENTRY IS REMOVABLE. An already-released entry is the record of a
  ///     message the model DID see, so a retraction that arrived late cannot erase delivered
  ///     work.</para></summary>
  /// <param name="pendingId">The identity the echo was rendered under.</param>
  /// <returns>True when an entry was removed.</returns>
  public bool RemovePendingUser(Guid pendingId)
  {
    if (pendingId == Guid.Empty)
    {
      return false;
    }

    for (int i = 0; i < Entries.Count; i++)
    {
      if (Entries[i] is UserMessageEntry { Pending: true } entry && entry.PendingId == pendingId)
      {
        Entries.RemoveAt(i);
        return true;
      }
    }

    return false;
  }

  /// <summary>Whether the echo rendered under <paramref name="pendingId"/> is still waiting to be
  ///     released. False for an id no entry carries, and for one already released - which is how
  ///     a caller tells 'the model has not seen this yet' from 'something already proved it did'
  ///     without holding a second copy of the transcript's own state.</summary>
  /// <param name="pendingId">The identity the echo was rendered under.</param>
  /// <returns>True while the entry is still pinned.</returns>
  public bool IsPending(Guid pendingId)
  {
    if (pendingId == Guid.Empty)
    {
      return false;
    }

    foreach (TranscriptEntry entry in Entries)
    {
      if (entry is UserMessageEntry { Pending: true } user && user.PendingId == pendingId)
      {
        return true;
      }
    }

    return false;
  }


  public void AddToolCall(string name, string arguments)
  {
    CloseOpen();
    ToolElapsedHandle elapsed = new(ToolElapsed.Format(0));
    int index = Append(new ToolCallEntry(name, arguments, elapsed));
    _runningTool = (index, SecondsNow(), elapsed);
  }

  public void AddToolResult(string name, string summary, string fullContent, bool isError, string? title = null,
      IReadOnlyList<TranscriptImage>? images = null)
  {
    CloseOpen();
    double elapsed = _runningTool is { } running ? SecondsNow() - running.StartSeconds : 0;
    _runningTool = null;
    _ = Append(new ToolResultEntry(name, summary, fullContent, isError, ToolElapsed.Format(elapsed), title, images));
  }

  public void AddNotice(string text)
  {
    CloseOpen();
    _ = Append(new NoticeEntry(text));
  }

  /// <summary>Lands the session's bootstrap context entry — the transcript's first
  ///     line, appended at construction before any restore or turn.</summary>
  public void AddBootstrap(BootstrapEntry entry)
  {
    CloseOpen();
    _ = Append(entry);
  }

  /// <summary>Lands one system message the agent loop appended mid-turn (nudge,
  ///     continuation prompt, prune-failure notice). Loop-voice, persisted in the
  ///     conversation — unlike a host notice, which is transient session chatter.</summary>
  public void AddSystemMessage(string text)
  {
    CloseOpen();
    _ = Append(new SystemMessageEntry(text));
  }

  /// <summary>Echoes a ! command as the user typed it (before execution).
  ///     User-voice rule: like user entries, appending never triggers auto-scroll.
  ///     Command entries are the user's own actions, not agent output.</summary>
  public void AddCommandRun(string command)
  {
    CloseOpen();
    _ = Append(new CommandRunEntry(command));
  }

  /// <summary>How many trailing output lines one command card keeps on screen.</summary>
  public const int DefaultCommandTailLines = 200;

  /// <summary>Lands the output card for a ! command that is about to run, and returns the
  ///     handle its lines and outcome are written to. Not user-voice — the card arriving while
  ///     the reader rests at the bottom scrolls into view.</summary>
  /// <param name="command">The command text the card names.</param>
  /// <param name="tailLines">How many trailing lines the card keeps.</param>
  public CommandRunHandle BeginCommandResult(string command, int tailLines = DefaultCommandTailLines)
  {
    ArgumentNullException.ThrowIfNull(command);
    CloseOpen();
    CommandRunHandle handle = new(tailLines);
    _ = Append(new CommandResultEntry(command, handle));
    return handle;
  }

  /// <summary>Adds one output line the running command just wrote to its card.</summary>
  /// <param name="handle">The card's handle.</param>
  /// <param name="line">The line, without its terminator.</param>
  public void AppendCommandOutput(CommandRunHandle handle, string line)
  {
    ArgumentNullException.ThrowIfNull(handle);
    handle.AppendLine(line);
    TailGrew?.Invoke();
  }

  /// <summary>Ends a command card with the recorded run: its id, exit code, and timeout flag.</summary>
  /// <param name="handle">The card's handle.</param>
  /// <param name="run">The stored run.</param>
  public void CompleteCommandResult(CommandRunHandle handle, CommandRun run)
  {
    ArgumentNullException.ThrowIfNull(handle);
    ArgumentNullException.ThrowIfNull(run);
    handle.Complete(run);
    TailGrew?.Invoke();
  }

  /// <summary>Ends a command card whose command could not run, stating the reason.</summary>
  /// <param name="handle">The card's handle.</param>
  /// <param name="message">The failure's message.</param>
  public void FailCommandResult(CommandRunHandle handle, string message)
  {
    ArgumentNullException.ThrowIfNull(handle);
    handle.Fail(message);
    TailGrew?.Invoke();
  }

  /// <summary>Lands one completed ! command's captured output as a finished card: a bounded
  ///     tail (the full output lives in the command_runs table; command_output reads it back).
  ///     Not user-voice — a result arriving while stuck scrolls into view.</summary>
  /// <param name="run">The stored run.</param>
  /// <param name="tailLines">How many trailing lines the card keeps.</param>
  public void AddCommandResult(CommandRun run, int tailLines = DefaultCommandTailLines)
  {
    ArgumentNullException.ThrowIfNull(run);
    CommandRunHandle handle = BeginCommandResult(run.Command, tailLines);
    CompleteCommandResult(handle, run);
  }

  /// <summary>Raised when an existing entry's content grew or settled in place — a running
  ///     command's output card — so the view can keep the tail in view the way it does for an
  ///     appended entry.</summary>
  public event Action? TailGrew;

  public void EndIteration() => CloseOpen();

  /// <summary>Disposes every decoded bitmap while KEEPING the entries: a card that stays on
  ///     screen as a finished record must still render what ran, and the image payloads are the
  ///     only thing that goes.</summary>
  public void ReleaseEntries() => ReleaseImages(keepEntries: true);

  /// <summary>Disposes every decoded bitmap and clears the entries.</summary>
  public void DisposeEntries() => ReleaseImages(keepEntries: false);

  /// <summary>Drops every decoded bitmap and disposes it, keeping or clearing the entries.
  ///     <para>THE REFERENCE GOES BEFORE THE PAYLOAD DOES. A kept entry is still on screen, so an
  ///     Image control stays bound to its bitmap; disposing that bitmap first leaves the control
  ///     holding a disposed object, and the next measure pass throws inside
  ///     <c>Image.MeasureOverride</c>, which on the UI thread terminates the process. Each entry
  ///     is therefore replaced with an image-free copy first, which unbinds the control, and the
  ///     bitmaps are disposed only once nothing references them.</para>
  ///     <para>BOTH IMAGE-BEARING KINDS ARE COVERED: a user message carries pasted images as well
  ///     as a tool result, and both render through the same binding.</para></summary>
  /// <param name="keepEntries">Whether the entries stay (a card still on screen) or clear.</param>
  private void ReleaseImages(bool keepEntries)
  {
    List<TranscriptImage> released = [];
    for (int i = 0; i < Entries.Count; i++)
    {
      if (ImagesOf(Entries[i]) is { } images)
      {
        released.AddRange(images);
        Entries[i] = WithoutImages(Entries[i]);
      }
    }

    if (!keepEntries)
    {
      Entries.Clear();
      // THE OPEN-BLOCK BOOKKEEPING GOES WITH THE ENTRIES. A stale index here would make the next
      // CloseOpen read past the end of a cleared collection, which throws on a UI post.
      _openIndex = -1;
      _openReasoning = null;
      _runningTool = null;
    }

    foreach (TranscriptImage image in released)
    {
      image.Dispose();
    }
  }

  /// <summary>The decoded images one entry carries, or null when it carries none.</summary>
  private static IReadOnlyList<TranscriptImage>? ImagesOf(TranscriptEntry entry) => entry switch
  {
    ToolResultEntry { Images: { } images } => images,
    UserMessageEntry { Images: { } images } => images,
    _ => null,
  };

  /// <summary>The same entry with its images detached, so nothing renders a payload that is about
  ///     to be disposed.</summary>
  private static TranscriptEntry WithoutImages(TranscriptEntry entry) => entry switch
  {
    ToolResultEntry result => result with { Images = null },
    UserMessageEntry user => user with { Images = null },
    _ => entry,
  };

  /// <summary>
  /// Replays a persisted transcript into the entries list — the resume surface, called
  /// once on a fresh transcript. User → user entry; plain assistant → assistant entry;
  /// an assistant tool-call message → its text (when non-empty) plus one call entry per
  /// call; a tool result → result entry with the tool name resolved from the preceding
  /// assistant batch by <see cref="Message.ToolCallId"/> ("tool" when unresolvable);
  /// system messages (nudges, continuation prompts) → system-message entries. Reasoning traces and
  /// stream notices are never persisted, so a restored transcript shows content only.
  /// </summary>
  public void Restore(IReadOnlyList<Message> messages)
  {
    ArgumentNullException.ThrowIfNull(messages);
    _persistedCallNames.Clear();
    AppendPersisted(messages);
  }

  /// <summary>Appends persisted messages to a transcript that is already rendering (issue
  ///     #329): a running agent's messages land in the shared store at its own safe points,
  ///     so its card is filled by repeated appends rather than one replay.
  ///     <para>THE CALL-NAME MAP PERSISTS ACROSS CALLS. A tool result can arrive in a later
  ///     append than the call it answers, and a per-call map would render that result as
  ///     'tool' - the name would depend on where a poll happened to fall.</para></summary>
  public void AppendPersisted(IReadOnlyList<Message> messages)
  {
    ArgumentNullException.ThrowIfNull(messages);
    foreach (Message message in messages)
    {
      switch (message.Role)
      {
        case Role.User:
          AddUser(message.Content, DecodeUserImages(message));
          break;
        case Role.Assistant:
          RestoreAssistant(_persistedCallNames, message);
          break;
        case Role.Tool:
          Entries.Add(RestoredToolResult(_persistedCallNames, message));
          break;
        case Role.System:
          AddSystemMessage(message.Content);
          break;
        default:
          break;
      }
    }

    CloseOpen();
    _runningTool = null;
  }

  /// <summary>Tool-call names seen while replaying persisted messages, so a result landing in
  ///     a LATER append can still name the call it answers.</summary>
  private readonly Dictionary<string, string> _persistedCallNames = [];

  /// <summary>Restores one assistant message: its text (when non-empty) followed by one
  ///     call entry per requested tool call, recording names so the following results
  ///     can resolve theirs.</summary>
  private void RestoreAssistant(Dictionary<string, string> callNames, Message message)
  {
    CloseOpen();
    if (message.Content.Length > 0)
    {
      Entries.Add(new AssistantTextEntry(message.Content, IsOpen: false));
    }

    if (message.ToolCalls is { Count: > 0 } calls)
    {
      foreach (ToolCall call in calls)
      {
        callNames[call.Id] = call.Name;
        Entries.Add(new ToolCallEntry(call.Name, call.Arguments));
      }
    }
  }

  /// <summary>Builds the entry for one restored tool result, named from the preceding
  ///     assistant batch by tool-call id ("tool" when unresolvable). Transcripts
  ///     persist no error flag, so restored results render as non-errors.</summary>
  private static ToolResultEntry RestoredToolResult(Dictionary<string, string> callNames, Message message)
  {
    string name = message.ToolCallId is not null && callNames.TryGetValue(message.ToolCallId, out string? resolved)
        ? resolved
        : "tool";
    return new ToolResultEntry(name, "ok", message.Content, IsError: false);
  }

  /// <summary>Decodes a restored user message's image parts (issue #20); a payload
  ///     that no longer decodes degrades to a notice, never throws. The labels are
  ///     not persisted (parts carry no source label), so chips render unnamed.
  ///     <para>A STORED image renders from its file: the bytes are read off disk through the
  ///     session's store, so the transcript shows the picture without the database carrying it.
  ///     A file that is gone is the same notice a broken payload gets - the message still reads,
  ///     and what is missing is the picture.</para></summary>
  private List<TranscriptImage>? DecodeUserImages(Message message)
  {
    if (message.Parts is not { Count: > 0 } parts)
    {
      return null;
    }

    List<TranscriptImage>? decoded = null;
    foreach (MessagePart part in parts)
    {
      byte[]? bytes = part switch
      {
        MessagePart.ImagePart image => InlineBytes(image.Base64Data),
        MessagePart.ImageReferencePart stored => ReadStored(stored.Path),
        MessagePart.TextPart => null,
        _ => throw new InvalidOperationException(
            $"message part type {part.GetType().Name} has no restored render."),
      };
      if (bytes is not null)
      {
        AddDecoded(ref decoded, bytes);
      }
    }

    return decoded;
  }

  /// <summary>One inline payload's bytes, or null (with the issue #20 degradation notice) when it
  ///     no longer decodes.</summary>
  private byte[]? InlineBytes(string base64Data)
  {
    try
    {
      return Convert.FromBase64String(base64Data);
    }
    catch (FormatException)
    {
      AddNotice("[chat] a restored image could not be decoded and was skipped.");
      return null;
    }
  }

  /// <summary>Reads a stored image's bytes back through the session's store, or null (with a
  ///     notice naming the path) when no store is wired or the file is gone. The message still
  ///     reads; what is missing is the picture.</summary>
  private byte[]? ReadStored(string path)
  {
    Result<StoredImageContent> resolved = _storedImageResolver is { } resolver
        ? resolver(path)
        : Result.Failure<StoredImageContent>(new DomainError("ImageStoreUnwired",
            $"no image store is wired to read '{path}'."));
    if (resolved.IsSuccess)
    {
      return resolved.Value.Bytes.ToArray();
    }

    AddNotice("[chat] a stored image could not be read and was skipped: " + path);
    return null;
  }

  /// <summary>Decodes one payload into the rendered image list. A payload the decoder refuses
  ///     degrades to a notice - the entry renders regardless, which is the issue #20 no-crash
  ///     contract. The list is created on the first image, so a message with none stays null.
  ///     </summary>
  private void AddDecoded(ref List<TranscriptImage>? decoded, byte[] bytes)
  {
    try
    {
      decoded ??= [];
      decoded.Add(new TranscriptImage(bytes));
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
    {
      AddNotice("[chat] a restored image could not be decoded and was skipped.");
    }
  }

  public void AppendAssistantDelta(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    if (text.Length == 0)
    {
      return; // empty fragment — no information, no block change
    }

    if (_openIndex >= 0 && Entries[_openIndex] is AssistantTextEntry open)
    {
      // Replace notification drives re-render.
      Entries[_openIndex] = open with { Text = open.Text + text, IsOpen = true };
      return;
    }

    CloseOpen();
    _openIndex = Append(new AssistantTextEntry(text, IsOpen: true));
  }

  /// <summary>Withdraws the text the current attempt streamed: removes the entry at the open
  ///     block index when it is an assistant-text or reasoning entry, and leaves every other
  ///     entry alone. Committed tool cards, notices, closed entries and an earlier turn's
  ///     finished answer are not open, so none of them is removable here.</summary>
  public void RewindStreamedText()
  {
    if (_openIndex >= 0 && _openIndex < Entries.Count
        && Entries[_openIndex] is AssistantTextEntry or ReasoningEntry)
    {
      Entries.RemoveAt(_openIndex);
    }

    _openIndex = -1;
    _openReasoning = null;
  }

  public void AppendReasoning(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    if (text.Length == 0)
    {
      return; // empty fragment — no information, no block change
    }

    if (_openIndex >= 0 && Entries[_openIndex] is ReasoningEntry open && _openReasoning is not null)
    {
      _openReasoning.Append(text);
      Entries[_openIndex] = open with { Text = _openReasoning.Text, IsOpen = true };
      return;
    }

    CloseOpen();
    StreamedTextNormalizer normalizer = new();
    normalizer.Append(text);
    _openReasoning = normalizer;
    _openIndex = Append(new ReasoningEntry(normalizer.Text, IsOpen: true));
  }

  /// <summary>Abandons the running tool's timing at turn end: a call card left
  ///     running when the turn stops (user stop, error) keeps the zero stamp it
  ///     displayed while it ran, frozen against later ticks.</summary>
  public void EndTurn() => _runningTool = null;

  /// <summary>Advances the running tool card's elapsed display by mutating the
  ///     entry's elapsed handle (an INotifyPropertyChanged leaf the card header
  ///     binds to) — never by replacing the entry, whose replace-notification
  ///     would rebuild the card's Expander container mid-count-up (the chevron
  ///     re-animation / cannot-expand dropdown bug). Driven by the view's 80 ms
  ///     timer while busy; silent when the formatted display has not changed, so
  ///     idle time never re-renders the transcript.</summary>
  public void TickToolElapsed()
  {
    if (_runningTool is not { } running)
    {
      return;
    }

    running.Elapsed.Display = ToolElapsed.Format(SecondsNow() - running.StartSeconds);
  }

  /// <summary>Appends one entry in arrival order, or inserts it BEFORE the first pending
  ///     steering echo when one is pinned (issue #253 B3). THE PIN IS THE INVARIANT: while a
  ///     steering echo is pending it stays the LAST entry, so EVERY append - streamed text
  ///     and reasoning AND structural entries (tool calls, tool results, notices, system
  ///     lines, command echoes and their output) - lands above it. Honoring the pin for text
  ///     alone split the transcript in two: a tool call appended AFTER the echo while the
  ///     next iteration's thoughts were inserted BEFORE it, so every later thought rendered
  ///     above an earlier tool card. Returns the entry's index so open-block and
  ///     running-tool bookkeeping stay correct either way.</summary>
  private int Append(TranscriptEntry entry)
  {
    int pending = Entries.ToList().FindIndex(e => e is UserMessageEntry { Pending: true });
    if (pending < 0)
    {
      Entries.Add(entry);
      return Entries.Count - 1;
    }

    Entries.Insert(pending, entry);
    return pending;
  }

  private double SecondsNow() => _injectedClock is { } clock ? clock() : Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

  private void CloseOpen()
  {
    if (_openIndex >= Entries.Count)
    {
      // The collection was cleared out from under the index (a shutdown disposing entries);
      // there is no open block left to close.
      _openIndex = -1;
      _openReasoning = null;
      return;
    }

    if (_openIndex >= 0 && Entries[_openIndex] is AssistantTextEntry open)
    {
      Entries[_openIndex] = open with { IsOpen = false }; // markdown rendering begins
    }
    else if (_openIndex >= 0 && Entries[_openIndex] is ReasoningEntry reasoning)
    {
      Entries[_openIndex] = reasoning with { IsOpen = false }; // final markdown render
    }

    _openIndex = -1;
    _openReasoning = null;
  }
}
