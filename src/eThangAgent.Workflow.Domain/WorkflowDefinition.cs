namespace eThangAgent.WorkflowDomain;

/// <summary>One authored workflow: the C# script it runs, the metadata a catalog shows, and the
///     version each edit increments.
///     <para>IMMUTABLE. Every mutation returns a copy at the next version, so a run that
///     recorded the version it started from keeps that number when the document is edited
///     underneath it.</para>
///     <para>THE SCRIPT IS OPAQUE HERE. Compiling it is the ACL's business, so this record carries
///     source text and the script validator seam is what answers whether that text compiles.
///     </para>
///     <para>A REFUSAL NAMES THE FIELD. Every constructor-shaped entry point checks the fields it
///     is given and throws <see cref="WorkflowInputException"/> naming the offending one, because
///     the caller is usually a model filling a JSON payload and 'invalid input' tells it
///     nothing.</para></summary>
/// <param name="Id">The store-assigned id; 0 on a definition that has not been saved.</param>
/// <param name="Name">The catalog name. Non-blank.</param>
/// <param name="Description">Optional prose for the catalog.</param>
/// <param name="Script">The script itself. Non-blank; never compiled here.</param>
/// <param name="Version">1 on a new definition, incremented by every edit.</param>
/// <param name="EvidenceJson">Optional JSON declaring the evidence a node must produce before
///     it counts as done, or null when the workflow declares none.</param>
/// <param name="MaxConcurrency">How many session nodes this workflow may run at once; at least
///     1, where 1 means one session at a time.</param>
/// <param name="CreatedAt">When the definition was first saved.</param>
/// <param name="UpdatedAt">When it was last edited.</param>
public sealed record WorkflowDefinition(
    int Id,
    string Name,
    string? Description,
    string Script,
    int Version,
    string? EvidenceJson,
    int MaxConcurrency,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
  /// <summary>How many session nodes a workflow runs at once when it declares no limit: one,
  ///     so an author who says nothing gets the sequential behaviour rather than a fan-out.
  ///     </summary>
  public const int DefaultMaxConcurrency = 1;

  /// <summary>The limit a definition carries when it declares NO ceiling at all.
  ///     <para>IT IS A DIFFERENT FACT FROM ONE, and the difference is the whole point. A limit of
  ///     one says 'run one session at a time'; no limit says 'this definition does not constrain
  ///     the script', and a script's own fan-out width is then the only number in force. A
  ///     definition created from a file carries no limit unless its header declares one, because
  ///     the file's script is the author's statement of what it wants - and a harness default of
  ///     one would silently serialize every fan-out that script writes.</para></summary>
  public const int NoConcurrencyLimit = 0;

  /// <summary>True when this definition constrains how many sessions may run at once.</summary>
  public bool HasConcurrencyLimit => MaxConcurrency != NoConcurrencyLimit;

  /// <summary>The first version a saved definition carries.</summary>
  public const int FirstVersion = 1;

  /// <summary>The absolute path of the script file this definition was created from, or null
  ///     when it was created from inline source.
  ///     <para>IT IS WHAT TIES A DEFINITION TO A FILE. A definition created from a path is the
  ///     record of one script file's runs, so the catalog can say what the file last did and a
  ///     start can re-read the file rather than replay a stale copy. A definition created from
  ///     inline source has no file and is its own copy of the text.</para></summary>
  public string? ScriptPath { get; init; }

  /// <summary>Builds an unsaved definition (id 0) at <see cref="FirstVersion"/>.
  ///     <para>A null <paramref name="maxConcurrency"/> takes
  ///     <see cref="DefaultMaxConcurrency"/>; a supplied value below 1 is refused, because a
  ///     limit of zero is a workflow that can never run a session and an author who wrote it
  ///     meant something else.</para></summary>
  /// <param name="name">The catalog name.</param>
  /// <param name="script">The script.</param>
  /// <param name="description">Optional prose.</param>
  /// <param name="maxConcurrency">Optional concurrency limit; null takes the default.</param>
  /// <param name="evidenceJson">Optional evidence declaration.</param>
  /// <param name="now">The clock.</param>
  public static WorkflowDefinition New(string? name, string? script, string? description,
      int? maxConcurrency, string? evidenceJson, DateTimeOffset now) =>
      New(name, script, description, maxConcurrency, evidenceJson, now, DefaultMaxConcurrency);

  /// <summary>Builds an unsaved definition at <see cref="FirstVersion"/> with the stated
  ///     fallback for an omitted limit.
  ///     <para>THE FALLBACK IS A PARAMETER BECAUSE THE TWO CREATION ROUTES DIFFER. A definition
  ///     created from INLINE SOURCE has no author statement about concurrency beyond what the
  ///     caller passed, so it takes the documented default. A definition created from a FILE is
  ///     the record of that file's runs, and the file's script is the author's own statement - so
  ///     it carries <see cref="NoConcurrencyLimit"/> unless the caller or the header names one,
  ///     and the script's fan-out width is what applies.</para></summary>
  /// <param name="name">The catalog name.</param>
  /// <param name="script">The script.</param>
  /// <param name="description">Optional prose.</param>
  /// <param name="maxConcurrency">Optional concurrency limit; null takes
  ///     <paramref name="omitted"/>.</param>
  /// <param name="evidenceJson">Optional evidence declaration.</param>
  /// <param name="now">The clock.</param>
  /// <param name="omitted">The limit an omitted <paramref name="maxConcurrency"/> takes.
  ///     </param>
  public static WorkflowDefinition New(string? name, string? script, string? description,
      int? maxConcurrency, string? evidenceJson, DateTimeOffset now, int omitted)
  {
    string checkedName = RequireName(name);
    string checkedScript = RequireScript(script);
    int limit = maxConcurrency is { } supplied ? RequireConcurrency(supplied) : omitted;
    return new WorkflowDefinition(0, checkedName, Trimmed(description), checkedScript, FirstVersion,
        Trimmed(evidenceJson), limit, now, now);
  }

  /// <summary>Replaces the script, returning the next version. The script is not compiled here:
  ///     whether it compiles is the script validator seam's answer, and a caller that skips it has
  ///     skipped the check rather than hidden it.</summary>
  /// <param name="script">The new script.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithScript(string? script, DateTimeOffset now) =>
      this with { Script = RequireScript(script), Version = NextVersion, UpdatedAt = now };

  /// <summary>Records the script file this definition was created from, returning the next
  ///     version. A blank path clears it, which is what a definition created from inline source
  ///     carries.
  ///     <para>IT IS A VERSION, NOT A FIELD. A definition's identity to a run is the version it
  ///     started from, so a definition that starts naming a file is a different definition - and
  ///     a run recorded before the change keeps reporting the version it executed.</para></summary>
  /// <param name="scriptPath">The absolute script path, or null.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithScriptPath(string? scriptPath, DateTimeOffset now) =>
      this with { ScriptPath = Trimmed(scriptPath), Version = NextVersion, UpdatedAt = now };

  /// <summary>Renames the definition, returning the next version.</summary>
  /// <param name="name">The new name.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithName(string? name, DateTimeOffset now) =>
      this with { Name = RequireName(name), Version = NextVersion, UpdatedAt = now };

  /// <summary>Replaces the description, returning the next version. A blank description is
  ///     stored as null, because 'no description' has one spelling.</summary>
  /// <param name="description">The new description, or null.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithDescription(string? description, DateTimeOffset now) =>
      this with { Description = Trimmed(description), Version = NextVersion, UpdatedAt = now };

  /// <summary>Replaces the concurrency limit, returning the next version. A limit of
  ///     <see cref="NoConcurrencyLimit"/> clears the ceiling.</summary>
  /// <param name="maxConcurrency">The new limit; at least 1, or 0 for no ceiling.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithMaxConcurrency(int maxConcurrency, DateTimeOffset now) =>
      this with { MaxConcurrency = RequireConcurrency(maxConcurrency), Version = NextVersion, UpdatedAt = now };

  /// <summary>Replaces the evidence declaration, returning the next version. A blank
  ///     declaration is stored as null.</summary>
  /// <param name="evidenceJson">The new declaration, or null.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithEvidence(string? evidenceJson, DateTimeOffset now) =>
      this with { EvidenceJson = Trimmed(evidenceJson), Version = NextVersion, UpdatedAt = now };

  /// <summary>The version an edit produces.</summary>
  public int NextVersion => Version + 1;

  private static string RequireName(string? name) =>
      string.IsNullOrWhiteSpace(name)
          ? throw new WorkflowInputException(
              "a workflow definition needs a name; the name was blank.")
          : name.Trim();

  private static string RequireScript(string? script) =>
      string.IsNullOrWhiteSpace(script)
          ? throw new WorkflowInputException(
              "a workflow definition needs a script; the script was blank.")
          : script;

  private static int RequireConcurrency(int maxConcurrency) =>
      maxConcurrency < NoConcurrencyLimit
          ? throw new WorkflowInputException(
              $"maxConcurrency is {maxConcurrency}; it must be at least 1, where 1 means one session at a time, or 0 for no ceiling.")
          : maxConcurrency;

  private static string? Trimmed(string? value) =>
      string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
