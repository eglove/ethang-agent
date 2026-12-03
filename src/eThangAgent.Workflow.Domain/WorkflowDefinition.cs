namespace eThangAgent.WorkflowDomain;

/// <summary>One authored workflow: the YAML document, the metadata a catalog shows, and the
///     version each edit increments.
///     <para>IMMUTABLE. Every mutation returns a copy at the next version, so a run that
///     recorded the version it started from keeps that number when the document is edited
///     underneath it.</para>
///     <para>THE YAML IS OPAQUE HERE. The document type, the graph and the checkpoint belong to
///     the ACL that owns the runtime, so this record carries a string and the validator seam is
///     what answers whether that string is runnable.</para>
///     <para>A REFUSAL NAMES THE FIELD. Every constructor-shaped entry point checks the fields it
///     is given and throws <see cref="WorkflowInputException"/> naming the offending one, because
///     the caller is usually a model filling a JSON payload and 'invalid input' tells it
///     nothing.</para></summary>
/// <param name="Id">The store-assigned id; 0 on a definition that has not been saved.</param>
/// <param name="Name">The catalog name. Non-blank.</param>
/// <param name="Description">Optional prose for the catalog.</param>
/// <param name="Yaml">The document itself. Non-blank; never parsed here.</param>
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
    string Yaml,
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

  /// <summary>The first version a saved definition carries.</summary>
  public const int FirstVersion = 1;

  /// <summary>Builds an unsaved definition (id 0) at <see cref="FirstVersion"/>.
  ///     <para>A null <paramref name="maxConcurrency"/> takes
  ///     <see cref="DefaultMaxConcurrency"/>; a supplied value below 1 is refused, because a
  ///     limit of zero is a workflow that can never run a session and an author who wrote it
  ///     meant something else.</para></summary>
  /// <param name="name">The catalog name.</param>
  /// <param name="yaml">The document.</param>
  /// <param name="description">Optional prose.</param>
  /// <param name="maxConcurrency">Optional concurrency limit; null takes the default.</param>
  /// <param name="evidenceJson">Optional evidence declaration.</param>
  /// <param name="now">The clock.</param>
  public static WorkflowDefinition New(string? name, string? yaml, string? description,
      int? maxConcurrency, string? evidenceJson, DateTimeOffset now)
  {
    string checkedName = RequireName(name);
    string checkedYaml = RequireYaml(yaml);
    int limit = maxConcurrency is { } supplied ? RequireConcurrency(supplied) : DefaultMaxConcurrency;
    return new WorkflowDefinition(0, checkedName, Trimmed(description), checkedYaml, FirstVersion,
        Trimmed(evidenceJson), limit, now, now);
  }

  /// <summary>Replaces the document, returning the next version. The YAML is not validated
  ///     here: whether a document is runnable is the validator seam's answer, and a caller that
  ///     skips it has skipped the check rather than hidden it.</summary>
  /// <param name="yaml">The new document.</param>
  /// <param name="now">The clock.</param>
  public WorkflowDefinition WithYaml(string? yaml, DateTimeOffset now) =>
      this with { Yaml = RequireYaml(yaml), Version = NextVersion, UpdatedAt = now };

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

  /// <summary>Replaces the concurrency limit, returning the next version.</summary>
  /// <param name="maxConcurrency">The new limit; at least 1.</param>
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

  private static string RequireYaml(string? yaml) =>
      string.IsNullOrWhiteSpace(yaml)
          ? throw new WorkflowInputException(
              "a workflow definition needs yaml; the yaml was blank.")
          : yaml;

  private static int RequireConcurrency(int maxConcurrency) =>
      maxConcurrency < 1
          ? throw new WorkflowInputException(
              $"maxConcurrency is {maxConcurrency}; it must be at least 1, where 1 means one session at a time.")
          : maxConcurrency;

  private static string? Trimmed(string? value) =>
      string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
