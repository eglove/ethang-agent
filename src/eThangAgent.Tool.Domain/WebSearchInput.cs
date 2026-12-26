using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Validated input for the web_search tool: a non-blank query, an optional result
///     count (default 10, 1..20), plus the shared mandatory execution budget.</summary>
public sealed record WebSearchInput(string Query, int MaxResults)
{
  public const int DefaultMaxResults = 10;
  public const int MaxResultsCeiling = 20;
  private const string QueryName = "query";
  private const string MaxResultsName = "maxResults";
  private const string RequiredParamsText = "This tool requires query and timeoutSeconds.";
  private static readonly string[] AllowedNames = [QueryName, MaxResultsName, ToolTimeout.ParameterName];

  public static Result<WebSearchInput> Create(string jsonArguments) =>
      ToolArguments.ParseObject(jsonArguments)
          .Bind(json =>
          {
            DomainError? unknown = ToolArguments.RejectUnknownParameters(json, AllowedNames);
            return unknown is not null
              ? Result.Failure<JsonElement>(unknown)
              : Result.Success(json);
          })
          .Bind(ParseQueryAndCount);

  private static Result<WebSearchInput> ParseQueryAndCount(JsonElement json) =>
      ToolArguments.RequireString(json, QueryName, RequiredParamsText)
          .Bind(query => query.Trim().Length == 0
              ? Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  "'query' must not be blank."))
              : Result.Success(query.Trim()))
          .Bind(query => ToolArguments.OptionalInt(json, MaxResultsName)
              .Bind(ParseMaxResults)
              .Map(count => new WebSearchInput(query, count)));

  private static Result<int> ParseMaxResults(int? count)
  {
    int value = count ?? DefaultMaxResults;
    return value is < 1 or > MaxResultsCeiling
      ? Result.Failure<int>(new DomainError(ToolErrorCodes.InvalidParameterValue,
          $"'maxResults' must be between 1 and {MaxResultsCeiling} (got {value})."))
      : Result.Success(value);
  }
}
