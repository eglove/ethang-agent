using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed class WriteMarkdownTool(IPathResolver resolver, IFileWriteAccess files, IMarkdownNormalizer normalizer)
    : ITool, IWorkspaceScopedTool
{
  private readonly IPathResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
  private readonly IFileWriteAccess _files = files ?? throw new ArgumentNullException(nameof(files));
  private readonly IMarkdownNormalizer _normalizer = normalizer ?? throw new ArgumentNullException(nameof(normalizer));

  /// <inheritdoc />
  public ITool RootedAt(string workspaceRoot)
      => new WriteMarkdownTool(new WorkspacePathResolver(workspaceRoot), _files, _normalizer);

  public ToolDefinition Definition { get; } = new(
      "write_markdown",
      "Normalize markdown into canonical, well-formed markdown and return it or write it to a workspace file. " +
      "'markdown' is ordinary markdown source; it is parsed and re-rendered, so the result is regenerated from " +
      "structure rather than copied: blocks are separated by exactly one blank line, list markers and indentation " +
      "are canonical, ordered lists are renumbered, grid tables become pipe tables with aligned divider rows, " +
      "YAML frontmatter is delimited by ---, and every fenced code block is closed - an unclosed fence, ragged " +
      "table pipes, or inconsistent list indentation in the input cannot reach the output. Line endings are LF. " +
      "Without 'path', the normalized markdown is returned verbatim as the result (usable for db/state entries). " +
      "With optional 'path', the markdown is written to that workspace file through the same gate as write: an " +
      "existing file is refused unless overwrite is exactly true (omitting overwrite keeps the call create-only); " +
      "parent directories are never created. Output in write mode is a single annotation line " +
      "`[write_markdown <path>] created|overwritten, N bytes, LF|CRLF line endings` - the normalized markdown's " +
      "line endings are normalized to the target file's own convention (the project's for a new file) and a final " +
      "newline is inserted when the project's .editorconfig asks for one, so no EOL or trailing-newline handling is " +
      "needed around this tool. Errors begin with `Error [Code]:`.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
            new ToolParameter("markdown", ToolParameterType.Text,
                "The markdown source to normalize."),
            new ToolParameter("path", ToolParameterType.Text,
                "Optional. File target, workspace-relative or absolute-inside-workspace. Omit to receive the normalized markdown as the result."),
            new ToolParameter("overwrite", ToolParameterType.Flag,
                "Optional. Defaults to refusing replacement of an existing file; true replaces it."),
      ],
      ["timeoutSeconds", "markdown"],
      MutatesWorkspace: true,
      Keywords: ["markdown", "md", "format markdown", "write markdown", "normalize markdown"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<WriteMarkdownInput> parsed = WriteMarkdownInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<string> resolvedPath = parsed.Value.Path is null
        ? Result.Success("")
        : _resolver.Resolve(parsed.Value.Path);
    if (!resolvedPath.IsSuccess)
    {
      return Task.FromResult(Err(resolvedPath.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token =>
        NormalizeAndMaybeWriteAsync(resolvedPath.Value, parsed.Value, token), ct);
  }

  private async Task<ToolResult> NormalizeAndMaybeWriteAsync(string resolvedPath, WriteMarkdownInput args, CancellationToken ct)
  {
    string normalized = _normalizer.Normalize(args.Markdown);

    if (args.Path is null)
    {
      return new ToolResult(normalized, false);
    }

    Result<FileWriteOutcome> written = await _files.WriteFileAsync(resolvedPath, normalized, args.Overwrite!.Value, ct).ConfigureAwait(false);
    if (!written.IsSuccess)
    {
      return Err(written.Error);
    }

    FileWriteOutcome o = written.Value;
    return new ToolResult(
        $"[write_markdown {resolvedPath}] {(o.Created ? "created" : "overwritten")}, {o.BytesWritten} bytes, " +
        $"{LineEndings.Label(o.NormalizedTo)} line endings",
        false);
  }

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
