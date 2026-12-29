using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>grep: regex content search over the workspace. One call answers "where does this
///     text appear" without reading the tree. Input is strict: pattern mandatory (a .NET
///     regular expression); optional path scopes the search root; optional include limits it to
///     files whose name matches a Win32 glob; optional caseSensitive (default false); optional
///     maxResults (default 100, cap 500) bounds the output. Build output and VCS internals are
///     never searched. Output begins with an annotation line — metadata, not content — followed
///     by workspace-relative path:line: excerpt rows.</summary>
public sealed class GrepTool(IPathResolver resolver, IContentSearchAccess search)
    : ITool, IWorkspaceScopedTool
{
  private const int DefaultMaxResults = 100;
  private const int MaxResultsCap = 500;
  private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);
  private static readonly ContentSearchLimits Limits = new(MaxResultsCap, 1024 * 1024, 400);

  private readonly IPathResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
  private readonly IContentSearchAccess _search = search ?? throw new ArgumentNullException(nameof(search));

  /// <inheritdoc />
  public ITool RootedAt(string workspaceRoot)
      => new GrepTool(new WorkspacePathResolver(workspaceRoot), _search);

  public ToolDefinition Definition { get; } = new(
      "grep",
      "Search the workspace's text files for lines matching a regular expression (.NET syntax). timeoutSeconds and pattern are mandatory; optional path scopes the search to a workspace-relative subdirectory, optional include limits it to files whose name matches a Win32 glob (e.g. \"*.cs\"), optional caseSensitive (default false) makes matching case-sensitive, optional respectGitignore (default true) honours the .gitignore at the search root when one exists, optional maxResults (default 100, cap 500) bounds the output. Excludes build output and VCS internals automatically. Output begins with an annotation line in [brackets] — it is metadata, not content — followed by workspace-relative path:line: excerpt rows, one per matching line. Prefer this over reading files one by one when looking for text.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("pattern", ToolParameterType.Text,
              "Regular expression (.NET syntax), e.g. \"StatusLine\\w*\" or \"context\\s*=\". Matched against one line at a time."),
          new ToolParameter("path", ToolParameterType.Text,
              "Optional workspace-relative subdirectory to scope the search to."),
          new ToolParameter("include", ToolParameterType.Text,
              "Optional file name glob (* and ?), e.g. \"*.cs\". Matches file names only, not paths."),
          new ToolParameter("caseSensitive", ToolParameterType.Flag,
              "Optional; true matches case-sensitively (default false)."),
          new ToolParameter("respectGitignore", ToolParameterType.Flag,
              "Optional; true (the default) skips paths the .gitignore at the search root ignores, false searches them too."),
          new ToolParameter("maxResults", ToolParameterType.WholeNumber,
              "Optional cap on listed matching lines (default 100, maximum 500).", Minimum: 1),
      ],
      Keywords: ["search text", "search content", "find in files", "regex", "grep", "search code"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<JsonElement> parsed = ToolArguments.ParseObject(input.JsonArguments);
    return !parsed.IsSuccess
      ? Task.FromResult(Err(parsed.Error))
      : RunParsed(input, parsed.Value, ct);
  }

  private Task<ToolResult> RunParsed(RawToolInput input, JsonElement json, CancellationToken ct)
  {
    if (ToolArguments.RejectUnknownParameters(json, ToolTimeout.ParameterName, "pattern", "path", "include", "caseSensitive", "respectGitignore", "maxResults") is { } unknown)
    {
      return Task.FromResult(Err(unknown));
    }

    if (TryGetCaseSensitive(json, out bool caseSensitive) is { } caseError)
    {
      return Task.FromResult(Err(caseError));
    }

    if (TryGetRespectGitignore(json, out bool respectGitignore) is { } ignoreError)
    {
      return Task.FromResult(Err(ignoreError));
    }

    if (TryGetPattern(json, caseSensitive, out Regex pattern) is { } patternError)
    {
      return Task.FromResult(Err(patternError));
    }

    if (ResolveScopedRoot(json, out string scopedRoot) is { } rootError)
    {
      return Task.FromResult(Err(rootError));
    }

    if (TryGetInclude(json, out string? include) is { } includeError)
    {
      return Task.FromResult(Err(includeError));
    }

    if (TryGetMaxResults(json, out int maxResults) is { } maxError)
    {
      return Task.FromResult(Err(maxError));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout,
          token => SearchAsync(pattern, include, respectGitignore, scopedRoot, maxResults, token), ct);
  }

  /// <summary>Compiles the pattern, so an invalid expression is refused with the regex engine's
  ///     own message and the model can correct it.</summary>
  private static DomainError? TryGetPattern(JsonElement json, bool caseSensitive, out Regex pattern)
  {
    pattern = null!;
    if (!json.TryGetProperty("pattern", out JsonElement patternEl) || patternEl.ValueKind != JsonValueKind.String)
    {
      return new DomainError("InvalidParameter",
          "'pattern' is required and must be a string (a .NET regular expression).");
    }

    string text = patternEl.GetString()!.Trim();
    if (text.Length == 0)
    {
      return new DomainError("InvalidParameter", "'pattern' must not be empty.");
    }

    RegexOptions options = RegexOptions.CultureInvariant;
    if (!caseSensitive)
    {
      options |= RegexOptions.IgnoreCase;
    }

    try
    {
      pattern = new Regex(text, options, MatchTimeout);
      return null;
    }
    catch (ArgumentException ex)
    {
      return new DomainError("InvalidParameter", $"'pattern' is not a valid regular expression: {ex.Message}");
    }
  }

  private static DomainError? TryGetRespectGitignore(JsonElement json, out bool respectGitignore)
  {
    respectGitignore = true;
    if (!json.TryGetProperty("respectGitignore", out JsonElement el))
    {
      return null;
    }

    if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
    {
      return new DomainError("InvalidParameter", "'respectGitignore' must be true or false.");
    }

    respectGitignore = el.ValueKind == JsonValueKind.True;
    return null;
  }

  private static DomainError? TryGetCaseSensitive(JsonElement json, out bool caseSensitive)
  {
    caseSensitive = false;
    if (!json.TryGetProperty("caseSensitive", out JsonElement el))
    {
      return null;
    }

    if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
    {
      return new DomainError("InvalidParameter", "'caseSensitive' must be true or false.");
    }

    caseSensitive = el.ValueKind == JsonValueKind.True;
    return null;
  }

  private DomainError? ResolveScopedRoot(JsonElement json, out string scopedRoot)
  {
    scopedRoot = string.Empty;
    if (!json.TryGetProperty("path", out JsonElement pathEl))
    {
      return ResolveRoot(".", out scopedRoot);
    }

    DomainError? kind = pathEl.ValueKind == JsonValueKind.String
      ? null
      : new DomainError("InvalidParameter", "'path' must be a string.");
    return kind ?? ResolveRoot(pathEl.GetString()!, out scopedRoot);
  }

  private DomainError? ResolveRoot(string path, out string scopedRoot)
  {
    Result<string> resolved = _resolver.Resolve(path);
    scopedRoot = resolved.IsSuccess ? resolved.Value : string.Empty;
    return resolved.IsSuccess ? null : resolved.Error;
  }

  private static DomainError? TryGetInclude(JsonElement json, out string? include)
  {
    include = null;
    if (!json.TryGetProperty("include", out JsonElement includeEl))
    {
      return null;
    }

    if (includeEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(includeEl.GetString()))
    {
      return new DomainError("InvalidParameter", "'include' must be a non-empty string (a file name glob such as \"*.cs\").");
    }

    include = includeEl.GetString()!.Trim();
    return null;
  }

  private static DomainError? TryGetMaxResults(JsonElement json, out int maxResults)
  {
    maxResults = DefaultMaxResults;
    if (!json.TryGetProperty("maxResults", out JsonElement maxEl))
    {
      return null;
    }

    if (maxEl.ValueKind != JsonValueKind.Number || !maxEl.TryGetInt32(out int requested) || requested < 1)
    {
      return new DomainError("InvalidParameter", "'maxResults' must be a positive whole number.");
    }

    maxResults = Math.Min(requested, MaxResultsCap);
    return null;
  }

  private async Task<ToolResult> SearchAsync(Regex pattern, string? include, bool respectGitignore,
      string scopedRoot, int maxResults, CancellationToken ct)
  {
    ContentSearchLimits limits = new(maxResults, Limits.MaxFileBytes, Limits.MaxLineLength);
    Result<ContentSearchResult> found = await _search
        .SearchRegexAsync(scopedRoot, new ContentRegexQuery(pattern, include, respectGitignore), limits, ct)
        .ConfigureAwait(false);
    if (!found.IsSuccess)
    {
      return Err(found.Error);
    }

    ContentSearchResult result = found.Value;
    int files = result.Matches.Select(match => match.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    StringBuilder sb = new();
    _ = sb.AppendLine(CultureInfo.InvariantCulture,
        $"[grep pattern '{pattern}' -> {result.Matches.Count} matches in {files} files, {result.FilesScanned} files scanned]");
    foreach (ContentMatch match in result.Matches)
    {
      _ = sb.AppendLine(CultureInfo.InvariantCulture,
          $"{MakeRelative(scopedRoot, match.Path)}:{match.Line}: {match.Text}");
    }

    if (result.IsTruncated)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"[warning] showing {result.Matches.Count} matches and more exist; narrow the pattern, or scope with path or include");
    }

    return new ToolResult(sb.ToString().TrimEnd(), false);
  }

  private static string MakeRelative(string scopedRoot, string path)
  {
    try
    {
      string relative = Path.GetRelativePath(scopedRoot, path);
      return relative.Length == 0 ? "." : relative;
    }
    catch (Exception ex) when (ex is ArgumentException or ArgumentNullException)
    {
      return path;
    }
  }

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
