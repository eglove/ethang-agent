namespace eThangAgent.WorkflowDomain;

/// <summary>One script a workflow directory holds, as a catalog lists it: where it is, what it
///     calls itself, which directory it came from, whether it compiles, and whether it has
///     changed since its last run.
///     <para>A SCRIPT THAT DOES NOT COMPILE IS LISTED, NOT OMITTED. A file the catalog silently
///     dropped would be invisible exactly when its author needs to see it, so the first
///     compiler error travels with the entry and the listing names it.</para>
///     <para>SHADOWING IS RESOLVED AT THE CATALOG, NOT HERE. A name two directories both hold
///     resolves to the workspace entry, and the shadowed one is kept as a diagnostic - the same
///     contract the skill catalog follows.</para></summary>
/// <param name="Path">The absolute file path.</param>
/// <param name="Name">The name the script's header declares, or its file name when it declares
///     none.</param>
/// <param name="Description">The description the header declares, or null.</param>
/// <param name="Scope">Which preference list configured the directory it came from.</param>
/// <param name="Fingerprint">The content fingerprint of the script as it now stands.</param>
public sealed record WorkflowScriptEntry(
    string Path,
    string Name,
    string? Description,
    WorkflowDirectoryScope Scope,
    string Fingerprint)
{
  /// <summary>The first compiler error, or null when the script compiles.
  ///     <para>ONE ERROR IS ENOUGH TO LIST. A listing is a menu, not a compiler transcript: the
  ///     first fault is what tells an author the file is broken and roughly where, and
  ///     <c>workflow.validate</c> is the call that answers with all of them.</para></summary>
  public string? CompileError { get; init; }

  /// <summary>The fingerprint the script's last run recorded, or null when it has never run.
  ///     </summary>
  public string? LastRunFingerprint { get; init; }

  /// <summary>The id of the run the last-run fingerprint came from, or null when it has never
  ///     run.</summary>
  public int? LastRunId { get; init; }

  /// <summary>The status of the script's last run, or null when it has never run.</summary>
  public WorkflowRunStatus? LastRunStatus { get; init; }

  /// <summary>True when the script compiles.</summary>
  public bool Compiles => CompileError is null;

  /// <summary>True when the script has changed since the run that recorded
  ///     <see cref="LastRunFingerprint"/>.
  ///     <para>A SCRIPT THAT NEVER RAN IS NOT CHANGED. There is no earlier content to differ
  ///      from, so 'changed' would be a claim about a comparison nothing made.</para></summary>
  public bool ChangedSinceLastRun =>
      LastRunFingerprint is { } recorded
      && !string.Equals(recorded, Fingerprint, StringComparison.Ordinal);

  /// <summary>What the entry says about itself in one word: <c>never run</c>, <c>changed</c>, or
  ///     the last run's status.</summary>
  public string RunState =>
      LastRunFingerprint is null ? "never run" : RanState();

  /// <summary>What a script that has run says about itself: <c>changed</c> when its text differs
  ///     from the one its last run recorded, and the last run's status otherwise.
  ///     <para>IT KEYS OFF THE FINGERPRINT, not the status. A fingerprint is the one thing a run
  ///     always records about the script it executed, so 'never run' means no run left a record,
  ///     which is the same fact <see cref="ChangedSinceLastRun"/> compares against.</para></summary>
  private string RanState() =>
      ChangedSinceLastRun ? "changed" : RanWord();

  /// <summary>The last run's status as one lowercase word, or <c>ran</c> when no status was
  ///     recorded.</summary>
  private string RanWord() =>
      LastRunStatus is { } status ? WorkflowRunStatuses.Word(status) : "ran";
}

/// <summary>The scripts the configured directories hold, and what could not be read.
///     <para>THE LIST IS THE VISIBLE SET. A name two directories both hold appears once - the
///     workspace entry, because a workspace shadows a global one - and the shadowed copy is
///     named in <see cref="Diagnostics"/> rather than silently dropped.</para></summary>
/// <param name="Scripts">The visible scripts, in name order.</param>
/// <param name="Diagnostics">Collisions, unreadable directories and unreadable files, in scan
///     order.</param>
public sealed record WorkflowScriptCatalog(
    IReadOnlyList<WorkflowScriptEntry> Scripts,
    IReadOnlyList<string> Diagnostics)
{
  /// <summary>A catalog with nothing in it.</summary>
  public static WorkflowScriptCatalog Empty { get; } = new([], []);

  /// <summary>The entry at <paramref name="path"/>, or null when no directory holds it.
  ///     <para>THE PATH IS COMPARED CASE-INSENSITIVELY AND SEPARATOR-BLIND, because Windows
  ///      reports one file both ways and a caller that resolved a path itself would otherwise
  ///      miss the entry it just read.</para></summary>
  /// <param name="path">The path to find.</param>
  public WorkflowScriptEntry? Find(string? path) =>
      string.IsNullOrWhiteSpace(path)
          ? null
          : Scripts.FirstOrDefault(script =>
              string.Equals(Normalized(script.Path), Normalized(path), StringComparison.OrdinalIgnoreCase));

  /// <summary>The entry named <paramref name="name"/>, or null when none is.</summary>
  /// <param name="name">The name to find.</param>
  public WorkflowScriptEntry? Named(string? name) =>
      string.IsNullOrWhiteSpace(name)
          ? null
          : Scripts.FirstOrDefault(script =>
              string.Equals(script.Name, name, StringComparison.Ordinal));

  /// <summary><paramref name="path"/> with its separators normalized, so two spellings of one
  ///     file compare equal.</summary>
  /// <param name="path">The path to normalize.</param>
  private static string Normalized(string path) => path.Trim().Replace('\\', '/').TrimEnd('/');
}
