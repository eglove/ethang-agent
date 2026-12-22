using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed record GitHistoryToolInput(string Action, string? Sha, string? Path, int Take, string? From)
{
  public const string ActionLog = "log";
  public const string ActionShow = "show";
  public const string ActionBlame = "blame";
  public const int DefaultTake = 20;
  public const int MaxTake = 100;

  private const string ActionName = "action";
  private const string ShaName = "sha";
  private const string PathName = "path";
  private const string TakeName = "take";
  private const string FromName = "from";
  private const string Requirement = "This tool requires action and timeoutSeconds.";

  private static readonly string[] AllowedNames =
      [ActionName, ShaName, PathName, TakeName, FromName, ToolTimeout.ParameterName];

  private static readonly string[] Actions = [ActionLog, ActionShow, ActionBlame];

  public static Result<GitHistoryToolInput> Create(string jsonArguments) =>
      ToolArguments.ParseObject(jsonArguments)
          .Bind(json => ToolArguments.RejectUnknownParameters(json, AllowedNames) is { } unknown
              ? Result.Failure<JsonElement>(unknown)
              : Result.Success(json))
          .Bind(ParseFields);

  private static Result<GitHistoryToolInput> ParseFields(JsonElement json)
  {
    Result<string> action = ParseAction(json);
    if (!action.IsSuccess)
    {
      return Fail(action.Error);
    }

    Result<string?> sha = ParseOptionalText(json, ShaName);
    if (!sha.IsSuccess)
    {
      return Fail(sha.Error);
    }

    Result<string?> path = ParseOptionalText(json, PathName);
    if (!path.IsSuccess)
    {
      return Fail(path.Error);
    }

    Result<string?> from = ParseOptionalText(json, FromName);
    if (!from.IsSuccess)
    {
      return Fail(from.Error);
    }

    Result<int> take = ParseTake(json);
    return !take.IsSuccess
      ? Fail(take.Error)
      : ValidateForAction(new GitHistoryToolInput(action.Value, sha.Value, path.Value, take.Value, from.Value));
  }

  private static Result<string> ParseAction(JsonElement json) =>
      ToolArguments.RequireString(json, ActionName, Requirement)
          .Bind(action => Actions.Contains(action, StringComparer.Ordinal)
              ? Result.Success(action)
              : Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"Unknown action '{action}'. Admitted: log, show, blame.")));

  private static Result<string?> ParseOptionalText(JsonElement json, string name) =>
      ToolArguments.OptionalString(json, name)
          .Bind(text => text is { Length: 0 }
              ? Result.Failure<string?>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"'{name}' must be a non-empty string when provided."))
              : Result.Success(text));

  private static Result<int> ParseTake(JsonElement json) =>
      ToolArguments.OptionalInt(json, TakeName)
          .Bind(take => take is { } value && (value < 1 || value > MaxTake)
              ? Result.Failure<int>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"'{TakeName}' must be between 1 and {MaxTake} (got {value})."))
              : Result.Success(take ?? DefaultTake));

  private static Result<GitHistoryToolInput> ValidateForAction(GitHistoryToolInput input) =>
      input.Action switch
      {
        ActionLog => RejectForLog(input),
        ActionShow => RejectForShow(input),
        ActionBlame => RequirePath(input),
        _ => Result.Success(input),
      };

  private static Result<GitHistoryToolInput> RejectForLog(GitHistoryToolInput input) =>
      input.Sha is not null || input.Path is not null
        ? Fail(new DomainError(ToolErrorCodes.InvalidParameterValue,
            "action 'log' does not take 'sha' or 'path'; use 'from' and 'take' to page."))
        : Result.Success(input);

  private static Result<GitHistoryToolInput> RejectForShow(GitHistoryToolInput input) =>
      input.From is not null || input.Take != DefaultTake
        ? Fail(new DomainError(ToolErrorCodes.InvalidParameterValue,
            "action 'show' does not take 'from' or 'take'."))
        : Result.Success(input);

  private static Result<GitHistoryToolInput> RequirePath(GitHistoryToolInput input) =>
      input.Path is null
        ? Fail(new DomainError(ToolErrorCodes.MissingParameter, "action 'blame' requires 'path'."))
        : Result.Success(input);

  private static Result<GitHistoryToolInput> Fail(DomainError error) =>
      Result.Failure<GitHistoryToolInput>(error);
}
