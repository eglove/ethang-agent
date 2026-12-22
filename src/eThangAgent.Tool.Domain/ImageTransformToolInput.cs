using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed record ImageTransformToolInput(
    string Path,
    ImageTransformAction Action,
    int? Width,
    int? Height,
    int? X,
    int? Y,
    int? Angle,
    string? Format,
    int? Quality,
    string? Output,
    bool Overwrite)
{
  private const int MaxDimension = 8192;

  private const string PathName = "path";
  private const string ActionName = "action";
  private const string WidthName = "width";
  private const string HeightName = "height";
  private const string XName = "x";
  private const string YName = "y";
  private const string AngleName = "angle";
  private const string FormatName = "format";
  private const string QualityName = "quality";
  private const string OutputName = "output";
  private const string OverwriteName = "overwrite";
  private const string Requirement = "This tool requires path, action, and timeoutSeconds.";

  private static readonly string[] AllowedNames =
  [
      PathName, ActionName, WidthName, HeightName, XName, YName, AngleName, FormatName, QualityName,
      OutputName, OverwriteName, ToolTimeout.ParameterName,
  ];

  public static Result<ImageTransformToolInput> Create(string jsonArguments) =>
      ToolArguments.ParseObject(jsonArguments)
          .Bind(json => ToolArguments.RejectUnknownParameters(json, AllowedNames) is { } unknown
              ? Result.Failure<JsonElement>(unknown)
              : Result.Success(json))
          .Bind(ParseFields);

  private static Result<ImageTransformToolInput> ParseFields(JsonElement json)
  {
    Result<string> path = ParsePath(json);
    if (!path.IsSuccess)
    {
      return Fail(path.Error);
    }

    Result<ImageTransformAction> action = ParseAction(json);
    if (!action.IsSuccess)
    {
      return Fail(action.Error);
    }

    Result<Numbers> numbers = ParseNumbers(json);
    if (!numbers.IsSuccess)
    {
      return Fail(numbers.Error);
    }

    Result<string?> format = ParseFormat(json);
    if (!format.IsSuccess)
    {
      return Fail(format.Error);
    }

    Result<string?> output = ParseOutput(json);
    if (!output.IsSuccess)
    {
      return Fail(output.Error);
    }

    Result<bool?> overwrite = ToolArguments.OptionalBool(json, OverwriteName);
    if (!overwrite.IsSuccess)
    {
      return Fail(overwrite.Error);
    }

    ImageTransformToolInput input = new(
        path.Value, action.Value,
        numbers.Value.Width, numbers.Value.Height, numbers.Value.X, numbers.Value.Y,
        numbers.Value.Angle, format.Value, numbers.Value.Quality, output.Value, overwrite.Value ?? false);
    return ValidateForAction(input);
  }

  private static Result<string> ParsePath(JsonElement json) =>
      ToolArguments.RequireString(json, PathName, Requirement)
          .Bind(path => path.Length == 0
              ? Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  "'path' must be a non-empty string."))
              : Result.Success(path));

  private static Result<ImageTransformAction> ParseAction(JsonElement json) =>
      ToolArguments.RequireString(json, ActionName, Requirement)
          .Bind(action => action switch
          {
            "resize" => Result.Success(ImageTransformAction.Resize),
            "crop" => Result.Success(ImageTransformAction.Crop),
            "rotate" => Result.Success(ImageTransformAction.Rotate),
            "convert" => Result.Success(ImageTransformAction.Convert),
            "metadata" => Result.Success(ImageTransformAction.Metadata),
            _ => Result.Failure<ImageTransformAction>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                $"Unknown action '{action}'. Admitted: resize, crop, rotate, convert, metadata.")),
          });

  private static Result<Numbers> ParseNumbers(JsonElement json)
  {
    Result<int?> width = OptionalBoundedInt(json, WidthName, 1, MaxDimension);
    if (!width.IsSuccess)
    {
      return FailNumbers(width.Error);
    }

    Result<int?> height = OptionalBoundedInt(json, HeightName, 1, MaxDimension);
    if (!height.IsSuccess)
    {
      return FailNumbers(height.Error);
    }

    Result<int?> x = OptionalBoundedInt(json, XName, 0, MaxDimension);
    if (!x.IsSuccess)
    {
      return FailNumbers(x.Error);
    }

    Result<int?> y = OptionalBoundedInt(json, YName, 0, MaxDimension);
    if (!y.IsSuccess)
    {
      return FailNumbers(y.Error);
    }

    Result<int?> angle = OptionalBoundedInt(json, AngleName, 0, 360);
    if (!angle.IsSuccess)
    {
      return FailNumbers(angle.Error);
    }

    Result<int?> quality = OptionalBoundedInt(json, QualityName, 1, 100);
    return !quality.IsSuccess
      ? FailNumbers(quality.Error)
      : Result.Success(new Numbers(width.Value, height.Value, x.Value, y.Value, angle.Value, quality.Value));
  }

  private static Result<int?> OptionalBoundedInt(JsonElement json, string name, int min, int max) =>
      ToolArguments.OptionalInt(json, name)
          .Bind(value => value is { } v && (v < min || v > max)
              ? Result.Failure<int?>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  $"'{name}' must be between {min} and {max} (got {v})."))
              : Result.Success(value));

  private static Result<string?> ParseFormat(JsonElement json) =>
      ToolArguments.OptionalString(json, FormatName)
          .Bind(format => format switch
          {
            null => Result.Success<string?>(null),
            "png" or "jpeg" => Result.Success<string?>(format),
            _ => Result.Failure<string?>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                $"Unknown format '{format}'. Admitted: png, jpeg.")),
          });

  private static Result<string?> ParseOutput(JsonElement json) =>
      ToolArguments.OptionalString(json, OutputName)
          .Bind(output => output is { Length: 0 }
              ? Result.Failure<string?>(new DomainError(ToolErrorCodes.InvalidParameterValue,
                  "'output' must be a non-empty path when provided."))
              : Result.Success(output));

  private static Result<ImageTransformToolInput> ValidateForAction(ImageTransformToolInput input) =>
      input.Action switch
      {
        ImageTransformAction.Resize => RequireAnyDimension(input),
        ImageTransformAction.Crop => RequireCropRect(input),
        ImageTransformAction.Rotate => RequireRightAngle(input),
        ImageTransformAction.Convert => RequireFormat(input),
        ImageTransformAction.Metadata => Result.Success(input),
        _ => Result.Success(input),
      };

  private static Result<ImageTransformToolInput> RequireAnyDimension(ImageTransformToolInput input) =>
      input.Width is null && input.Height is null
        ? Fail(new DomainError(ToolErrorCodes.MissingParameter,
            "action 'resize' requires 'width' or 'height' (or both)."))
        : Result.Success(input);

  private static Result<ImageTransformToolInput> RequireCropRect(ImageTransformToolInput input) =>
      input.X is null || input.Y is null || input.Width is null || input.Height is null
        ? Fail(new DomainError(ToolErrorCodes.MissingParameter,
            "action 'crop' requires 'x', 'y', 'width', and 'height'."))
        : Result.Success(input);

  private static Result<ImageTransformToolInput> RequireRightAngle(ImageTransformToolInput input) =>
      input.Angle switch
      {
        null => Fail(new DomainError(ToolErrorCodes.MissingParameter,
            "action 'rotate' requires 'angle' (90, 180, or 270).")),
        90 or 180 or 270 => Result.Success(input),
        _ => Fail(new DomainError(ToolErrorCodes.InvalidParameterValue,
            $"'angle' must be 90, 180, or 270 (got {input.Angle.Value}).")),
      };

  private static Result<ImageTransformToolInput> RequireFormat(ImageTransformToolInput input) =>
      input.Format is null
        ? Fail(new DomainError(ToolErrorCodes.MissingParameter,
            "action 'convert' requires 'format' (png or jpeg)."))
        : Result.Success(input);

  private static Result<ImageTransformToolInput> Fail(DomainError error) =>
      Result.Failure<ImageTransformToolInput>(error);

  private static Result<Numbers> FailNumbers(DomainError error) =>
      Result.Failure<Numbers>(error);

  private readonly record struct Numbers(int? Width, int? Height, int? X, int? Y, int? Angle, int? Quality);
}
