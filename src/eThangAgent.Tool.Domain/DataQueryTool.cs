using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Query, validate, or pretty-print a JSON or YAML file. The path is resolved and
///     refused outside the workspace before the seam is touched; the seam turns both formats
///     into one JSON tree so the query and validation rules are written once.</summary>
public sealed class DataQueryTool(IPathResolver resolver, IStructuredDataAccess data) : ITool, IWorkspaceScopedTool
{
  private readonly IPathResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
  private readonly IStructuredDataAccess _data = data ?? throw new ArgumentNullException(nameof(data));

  /// <inheritdoc />
  public ITool RootedAt(string workspaceRoot)
      => new DataQueryTool(new WorkspacePathResolver(workspaceRoot), _data);

  public ToolDefinition Definition { get; } = new(
      "data_query",
      "Query, validate, or pretty-print a JSON or YAML file. timeoutSeconds, path, and action are mandatory; " +
      "query is required when action is query; format is optional (json or yaml, inferred from the file extension " +
      "when omitted). Actions: validate reports whether the file parses; query selects a value with a dot/bracket " +
      "path (keys separated by '.', array indexes in brackets like [0], quoted keys like [\"a.b\"]; an empty path " +
      "or '.' selects the whole document) and renders it; format pretty-prints the whole document. JSON is parsed " +
      "leniently (comments and trailing commas are accepted). Output begins with an annotation line " +
      "[data_query resolved-path format action] followed by the result on the next line(s). Errors begin with " +
      "Error [Code]:. Error codes: InvalidParameterType, InvalidParameterValue, MissingParameter, UnknownParameter, " +
      "PathOutsideWorkspace, InvalidData (the file could not be parsed), QueryNotFound (the path has no such member), " +
      "QueryFailed (the file could not be read).",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("path", ToolParameterType.Text,
              "Structured-data file path, workspace-relative or absolute-inside-workspace."),
          new ToolParameter("action", ToolParameterType.Text,
              "Required. One of: query, validate, format."),
          new ToolParameter("query", ToolParameterType.Text,
              "Optional. A dot/bracket path; required when action is query."),
          new ToolParameter("format", ToolParameterType.Text,
              "Optional. json or yaml; inferred from the file extension when omitted."),
      ],
      [ToolTimeout.ParameterName, "path", "action"],
      Keywords: ["json", "yaml", "query json", "validate json", "format json", "data file"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<DataQueryToolInput> parsed = DataQueryToolInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<string> resolved = _resolver.Resolve(parsed.Value.Path);
    if (!resolved.IsSuccess)
    {
      return Task.FromResult(Err(resolved.Error));
    }

    Result<StructuredDataFormat> format = ResolveFormat(parsed.Value.Format, resolved.Value);
    if (!format.IsSuccess)
    {
      return Task.FromResult(Err(format.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout,
          token => RunAsync(parsed.Value, resolved.Value, format.Value, token), ct);
  }

  private async Task<ToolResult> RunAsync(
      DataQueryToolInput args, string path, StructuredDataFormat format, CancellationToken ct)
  {
    Result<JsonElement> parsed = await _data.ParseAsync(path, format, ct).ConfigureAwait(false);
    if (!parsed.IsSuccess)
    {
      return Err(parsed.Error);
    }

    string annotation = $"[data_query {path} {FormatName(format)} {args.Action}]";
    if (args.Action == DataQueryToolInput.ActionValidate)
    {
      return new ToolResult(annotation + "\nvalid", false);
    }

    JsonElement selected = parsed.Value;
    if (args.Action == DataQueryToolInput.ActionQuery)
    {
      Result<JsonElement> found = StructuredDataPath.Select(parsed.Value, args.Query!);
      if (!found.IsSuccess)
      {
        return Err(found.Error);
      }

      selected = found.Value;
    }

    Result<string> rendered = await _data.RenderAsync(selected, format, ct).ConfigureAwait(false);
    return !rendered.IsSuccess
        ? Err(rendered.Error)
        : new ToolResult(annotation + "\n" + rendered.Value, false);
  }

  private static Result<StructuredDataFormat> ResolveFormat(StructuredDataFormat? explicitFormat, string path) =>
      explicitFormat is { } chosen ? Result.Success(chosen) : InferFormat(path);

  private static Result<StructuredDataFormat> InferFormat(string path)
  {
    string extension = Path.GetExtension(path).ToUpperInvariant();
    return extension switch
    {
      ".JSON" => Result.Success(StructuredDataFormat.Json),
      ".YAML" or ".YML" => Result.Success(StructuredDataFormat.Yaml),
      _ => Result.Failure<StructuredDataFormat>(new DomainError(ToolErrorCodes.InvalidParameterValue,
          $"Cannot infer the format from '{path}'. Pass format as 'json' or 'yaml'.")),
    };
  }

  private static string FormatName(StructuredDataFormat format) =>
      format == StructuredDataFormat.Json ? "json" : "yaml";

  private static ToolResult Err(DomainError error) => new(
      $"Error [{error.Code}]: {error.Message}", true);
}
