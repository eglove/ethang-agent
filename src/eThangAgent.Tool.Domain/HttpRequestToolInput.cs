using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed record HttpRequestToolInput(
    string Method,
    Uri Url,
    IReadOnlyDictionary<string, string> Headers,
    string? Body)
{
  private const string MethodName = "method";
  private const string UrlName = "url";
  private const string HeadersName = "headers";
  private const string BodyName = "body";
  private const string Requirement =
      "This tool requires method, url, and timeoutSeconds; headers and body are optional.";

  private static readonly string[] AllowedNames =
      [MethodName, UrlName, HeadersName, BodyName, ToolTimeout.ParameterName];

  private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"];

  public static Result<HttpRequestToolInput> Create(string jsonArguments) =>
      ToolArguments.ParseObject(jsonArguments)
          .Bind(json => ToolArguments.RejectUnknownParameters(json, AllowedNames) is { } unknown
              ? Result.Failure<JsonElement>(unknown)
              : Result.Success(json))
          .Bind(ParseFields);

  private static Result<HttpRequestToolInput> ParseFields(JsonElement json)
  {
    Result<string> method = ParseMethod(json);
    if (!method.IsSuccess)
    {
      return Fail(method.Error);
    }

    Result<Uri> url = ParseUrl(json);
    if (!url.IsSuccess)
    {
      return Fail(url.Error);
    }

    Result<IReadOnlyDictionary<string, string>> headers = ParseHeaders(json);
    if (!headers.IsSuccess)
    {
      return Fail(headers.Error);
    }

    Result<string?> body = ToolArguments.OptionalString(json, BodyName);
    return !body.IsSuccess
      ? Fail(body.Error)
      : Result.Success(new HttpRequestToolInput(method.Value, url.Value, headers.Value, body.Value));
  }

  private static Result<string> ParseMethod(JsonElement json) =>
      ToolArguments.RequireString(json, MethodName, Requirement)
          .Bind(method => Methods.Contains(method, StringComparer.Ordinal)
              ? Result.Success(method)
              : Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"Unknown method '{method}'. Admitted (uppercase): GET, POST, PUT, PATCH, DELETE, HEAD.")));

  private static Result<Uri> ParseUrl(JsonElement json) =>
      ToolArguments.RequireString(json, UrlName, Requirement)
          .Bind(text => Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed) && parsed.Scheme is "http" or "https"
              ? Result.Success(parsed)
              : Result.Failure<Uri>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"'url' must be an absolute http/https URL (got '{text}'). Other schemes are rejected.")));

  private static Result<IReadOnlyDictionary<string, string>> ParseHeaders(JsonElement json)
  {
    if (!json.TryGetProperty(HeadersName, out JsonElement headers))
    {
      return Result.Success<IReadOnlyDictionary<string, string>>(
          new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    if (headers.ValueKind != JsonValueKind.Object)
    {
      return Result.Failure<IReadOnlyDictionary<string, string>>(new DomainError(
          ToolErrorCodes.InvalidParameterType,
          $"'headers' must be an object of string values, but got {headers.ValueKind}."));
    }

    Dictionary<string, string> result = [];
    foreach (JsonProperty property in headers.EnumerateObject())
    {
      if (property.Value.ValueKind != JsonValueKind.String)
      {
        return Result.Failure<IReadOnlyDictionary<string, string>>(new DomainError(
            ToolErrorCodes.InvalidParameterType,
            $"'headers.{property.Name}' must be a string, but got {property.Value.ValueKind}."));
      }

      result[property.Name] = property.Value.GetString() ?? string.Empty;
    }

    return Result.Success<IReadOnlyDictionary<string, string>>(result);
  }

  private static Result<HttpRequestToolInput> Fail(DomainError error) =>
      Result.Failure<HttpRequestToolInput>(error);
}
