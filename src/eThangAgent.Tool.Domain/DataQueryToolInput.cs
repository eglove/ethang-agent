using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed record DataQueryToolInput(string Path, string Action, string? Query, StructuredDataFormat? Format)
{
  public const string ActionQuery = "query";
  public const string ActionValidate = "validate";
  public const string ActionFormat = "format";

  private const string PathName = "path";
  private const string ActionName = "action";
  private const string QueryName = "query";
  private const string FormatName = "format";
  private const string Requirement =
      "This tool requires path, action, and timeoutSeconds; query is required when action is query.";

  private static readonly string[] AllowedNames =
      [PathName, ActionName, QueryName, FormatName, ToolTimeout.ParameterName];

  private static readonly string[] Actions = [ActionQuery, ActionValidate, ActionFormat];

  public static Result<DataQueryToolInput> Create(string jsonArguments) =>
      ToolArguments.ParseObject(jsonArguments)
          .Bind(json => ToolArguments.RejectUnknownParameters(json, AllowedNames) is { } unknown
              ? Result.Failure<JsonElement>(unknown)
              : Result.Success(json))
          .Bind(ParseFields);

  private static Result<DataQueryToolInput> ParseFields(JsonElement json)
  {
    Result<string> path = ParsePath(json);
    if (!path.IsSuccess)
    {
      return Fail(path.Error);
    }

    Result<string> action = ParseAction(json);
    if (!action.IsSuccess)
    {
      return Fail(action.Error);
    }

    Result<string?> query = ParseQuery(json, action.Value);
    if (!query.IsSuccess)
    {
      return Fail(query.Error);
    }

    Result<StructuredDataFormat?> format = ParseFormat(json);
    return !format.IsSuccess
      ? Fail(format.Error)
      : Result.Success(new DataQueryToolInput(path.Value, action.Value, query.Value, format.Value));
  }

  private static Result<string> ParsePath(JsonElement json) =>
      ToolArguments.RequireString(json, PathName, Requirement)
          .Bind(path => path.Length == 0
              ? Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  "'path' must be a non-empty string."))
              : Result.Success(path));

  private static Result<string> ParseAction(JsonElement json) =>
      ToolArguments.RequireString(json, ActionName, Requirement)
          .Bind(action => Actions.Contains(action, StringComparer.Ordinal)
              ? Result.Success(action)
              : Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"Unknown action '{action}'. Admitted: query, validate, format.")));

  private static Result<string?> ParseQuery(JsonElement json, string action) =>
      ToolArguments.OptionalString(json, QueryName)
          .Bind(query => action == ActionQuery && string.IsNullOrWhiteSpace(query)
              ? Result.Failure<string?>(new DomainError(ToolErrorCodes.MissingParameter,
                  "Missing required parameter 'query'. action 'query' requires a query path."))
              : Result.Success(query));

  private static Result<StructuredDataFormat?> ParseFormat(JsonElement json) =>
      ToolArguments.OptionalString(json, FormatName)
          .Bind(format => format switch
          {
            null => Result.Success<StructuredDataFormat?>(null),
            "json" => Result.Success<StructuredDataFormat?>(StructuredDataFormat.Json),
            "yaml" => Result.Success<StructuredDataFormat?>(StructuredDataFormat.Yaml),
            _ => Result.Failure<StructuredDataFormat?>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                $"Unknown format '{format}'. Admitted: json, yaml.")),
          });

  private static Result<DataQueryToolInput> Fail(DomainError error) =>
      Result.Failure<DataQueryToolInput>(error);
}
