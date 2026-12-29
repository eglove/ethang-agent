using System.Globalization;
using System.Text.Json;
using CsCheck;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Property tests for the shared JSON-argument parsers: arbitrary text never throws
///     through ParseObject, a success is always an object, and every typed accessor agrees with
///     the JSON value kind it was handed.</summary>
[Trait("Category", "Property")]
public class ToolArgumentsPropertyTests
{
  private enum Mode
  {
    Alpha,
    Beta,
    Gamma,
  }

  private static readonly Gen<string> GenText = Gen.String[Gen.Char['a', 'z'], 0, 6];

  private static readonly Gen<string> GenJsonText = Gen.OneOf(
      Gen.Const("null"),
      Gen.Const("true"),
      Gen.Const("false"),
      Gen.Int[-1000, 1000].Select(v => v.ToString(CultureInfo.InvariantCulture)),
      Gen.Double[-1000.0, 1000.0].Select(v => v.ToString("R", CultureInfo.InvariantCulture)),
      GenText.Select(s => JsonSerializer.Serialize(s)),
      Gen.Const("[1,\"a\"]"),
      Gen.Const(/*lang=json,strict*/ "{\"k\":1}"));

  private static readonly Gen<string> GenKey = Gen.Int[0, 5].Select(i => "k" + i.ToString(CultureInfo.InvariantCulture));

  private static readonly Gen<(string[] Allowed, string[] Present)> GenKeySets =
      from allowed in GenKey.Array[0, 4]
      from present in GenKey.Array[0, 4]
      select (allowed.Distinct(StringComparer.Ordinal).ToArray(), present.Distinct(StringComparer.Ordinal).ToArray());

  [Fact]
  public void ParseObject_ArbitraryText_SucceedsExactlyForAJsonObject()
  {
    Gen.OneOf(Gen.String, GenJsonText).Sample(text =>
    {
      Result<JsonElement> result = ToolArguments.ParseObject(text);
      if (result.IsSuccess)
      {
        Assert.Equal(JsonValueKind.Object, result.Value.ValueKind);
      }
      else
      {
        Assert.Equal("InvalidJsonArguments", result.Error.Code);
        Assert.False(string.IsNullOrWhiteSpace(result.Error.Message));
      }
    });
  }

  [Fact]
  public void Parse_GeneratedTimeout_MatchesTheTimeoutParser()
  {
    Gen.OneOf(
        Gen.Int[-10, 4000].Select(seconds => "{\"timeoutSeconds\":" + seconds.ToString(CultureInfo.InvariantCulture) + "}"),
        Gen.Const("{}"),
        Gen.Const(/*lang=json,strict*/ "{\"timeoutSeconds\":\"10\"}"),
        Gen.Const(/*lang=json,strict*/ "{\"timeoutSeconds\":1.5}"),
        Gen.Const("not json"),
        Gen.Const("[1]"))
      .Sample(json =>
      {
        Result<JsonElement> obj = ToolArguments.ParseObject(json);
        Result<(JsonElement Json, TimeSpan Timeout)> parsed = ToolArguments.Parse(json);
        if (!obj.IsSuccess)
        {
          Assert.False(parsed.IsSuccess);
          Assert.Equal(obj.Error.Code, parsed.Error.Code);
          return;
        }

        Result<TimeSpan> direct = ToolTimeout.Parse(obj.Value);
        if (parsed.IsSuccess)
        {
          Assert.True(direct.IsSuccess);
          Assert.Equal(direct.ValueOrNull, parsed.Value.Timeout);
          Assert.Equal(direct.ValueOrNull, ToolArguments.TimeoutOf(parsed.Value.Json));
        }
        else
        {
          Assert.False(direct.IsSuccess);
          Assert.Equal(direct.Error?.Code, parsed.Error.Code);
          Assert.Equal(direct.Error?.Message, parsed.Error.Message);
        }
      });
  }

  [Fact]
  public void RejectUnknownParameters_ReportsEveryKeyOutsideTheAllowedSet()
  {
    GenKeySets.Sample(sample =>
    {
      JsonElement json = JsonElement.Parse(ObjectOf(sample.Present));
      DomainError? error = ToolArguments.RejectUnknownParameters(json, sample.Allowed);
      string[] unknown = [.. sample.Present.Where(key => !sample.Allowed.Contains(key, StringComparer.Ordinal))];
      if (unknown.Length == 0)
      {
        Assert.Null(error);
        return;
      }

      Assert.NotNull(error);
      Assert.Equal(ToolErrorCodes.UnknownParameter, error.Code);
      foreach (string name in unknown)
      {
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
      }
      Assert.Contains("Allowed: " + string.Join(", ", sample.Allowed) + ".", error.Message, StringComparison.Ordinal);
    });
  }

  [Fact]
  public void StringAccessors_AgreeWithTheValueKind()
  {
    GenJsonText.Sample(valueText =>
    {
      JsonElement json = JsonElement.Parse("{\"p\":" + valueText + "}");
      JsonElement element = json.GetProperty("p");
      bool isString = element.ValueKind == JsonValueKind.String;

      Result<string> required = ToolArguments.RequireString(json, "p", "Requirement tail.");
      Assert.Equal(isString, required.IsSuccess);
      if (isString)
      {
        Assert.Equal(element.GetString(), required.Value);
      }
      else
      {
        Assert.Equal(ToolErrorCodes.InvalidParameterType, required.Error?.Code);
      }

      Result<string?> optional = ToolArguments.OptionalString(json, "p");
      Assert.Equal(isString, optional.IsSuccess);
      if (isString)
      {
        Assert.Equal(element.GetString(), optional.ValueOrNull);
      }
      else
      {
        Assert.Equal(ToolErrorCodes.InvalidParameterType, optional.Error?.Code);
      }

      JsonElement empty = JsonElement.Parse("{}");
      Result<string> missing = ToolArguments.RequireString(empty, "p", "Requirement tail.");
      Assert.False(missing.IsSuccess);
      Assert.Equal(ToolErrorCodes.MissingParameter, missing.Error.Code);
      Assert.EndsWith("Requirement tail.", missing.Error.Message, StringComparison.Ordinal);
      Result<string?> absent = ToolArguments.OptionalString(empty, "p");
      Assert.True(absent.IsSuccess);
      Assert.Null(absent.ValueOrNull);
    });
  }

  [Fact]
  public void IntAccessors_AgreeWithTheValueKind()
  {
    GenJsonText.Sample(valueText =>
    {
      JsonElement json = JsonElement.Parse("{\"p\":" + valueText + "}");
      JsonElement element = json.GetProperty("p");
      int expected = 0;
      bool isInt = element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out expected);

      Result<int> required = ToolArguments.RequireInt(json, "p", "Requirement tail.");
      Assert.Equal(isInt, required.IsSuccess);
      if (isInt)
      {
        Assert.Equal(expected, required.Value);
      }
      else
      {
        Assert.Equal(ToolErrorCodes.InvalidParameterType, required.Error?.Code);
      }

      Result<int?> optional = ToolArguments.OptionalInt(json, "p");
      Assert.Equal(isInt, optional.IsSuccess);
      if (isInt)
      {
        Assert.Equal(expected, optional.ValueOrNull);
      }
      else
      {
        Assert.Equal(ToolErrorCodes.InvalidParameterType, optional.Error?.Code);
      }

      JsonElement empty = JsonElement.Parse("{}");
      Result<int> missing = ToolArguments.RequireInt(empty, "p", "Requirement tail.");
      Assert.False(missing.IsSuccess);
      Assert.Equal(ToolErrorCodes.MissingParameter, missing.Error.Code);
      Result<int?> absent = ToolArguments.OptionalInt(empty, "p");
      Assert.True(absent.IsSuccess);
      Assert.Null(absent.ValueOrNull);
    });
  }

  [Fact]
  public void BoolAccessors_AgreeWithTheValueKind()
  {
    GenJsonText.Sample(valueText =>
    {
      JsonElement json = JsonElement.Parse("{\"p\":" + valueText + "}");
      JsonElement element = json.GetProperty("p");
      bool isBool = element.ValueKind is JsonValueKind.True or JsonValueKind.False;

      Result<bool> required = ToolArguments.RequireBool(json, "p", "Requirement tail.");
      Assert.Equal(isBool, required.IsSuccess);
      if (isBool)
      {
        Assert.Equal(element.GetBoolean(), required.Value);
      }
      else
      {
        Assert.Equal(ToolErrorCodes.InvalidParameterType, required.Error?.Code);
      }

      Result<bool?> optional = ToolArguments.OptionalBool(json, "p");
      Assert.Equal(isBool, optional.IsSuccess);
      if (isBool)
      {
        Assert.Equal(element.GetBoolean(), optional.ValueOrNull);
      }
      else
      {
        Assert.Equal(ToolErrorCodes.InvalidParameterType, optional.Error?.Code);
      }

      JsonElement empty = JsonElement.Parse("{}");
      Result<bool> missing = ToolArguments.RequireBool(empty, "p", "Requirement tail.");
      Assert.False(missing.IsSuccess);
      Assert.Equal(ToolErrorCodes.MissingParameter, missing.Error.Code);
      Result<bool?> absent = ToolArguments.OptionalBool(empty, "p");
      Assert.True(absent.IsSuccess);
      Assert.Null(absent.ValueOrNull);
    });
  }

  [Fact]
  public void OptionalStringArray_AgreesWithTheArrayShape()
  {
    Gen.OneOf(GenJsonText.Array[0, 4].Select(items => "[" + string.Join(",", items) + "]"), GenJsonText)
      .Sample(valueText =>
      {
        JsonElement json = JsonElement.Parse("{\"p\":" + valueText + "}");
        JsonElement element = json.GetProperty("p");
        bool isStringArray = element.ValueKind == JsonValueKind.Array
            && element.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String);

        Result<IReadOnlyList<string>?> result = ToolArguments.OptionalStringArray(json, "p");
        Assert.Equal(isStringArray, result.IsSuccess);
        if (isStringArray)
        {
          string[] expected = [.. element.EnumerateArray().Select(item => item.GetString()!)];
          Assert.Equal(expected, result.ValueOrNull);
        }
        else
        {
          Assert.Equal(ToolErrorCodes.InvalidParameterType, result.Error?.Code);
        }

        Result<IReadOnlyList<string>?> absent = ToolArguments.OptionalStringArray(JsonElement.Parse("{}"), "p");
        Assert.True(absent.IsSuccess);
        Assert.Null(absent.ValueOrNull);
      });
  }

  [Fact]
  public void ParseEnum_AcceptsOnlyAnExactOrdinalAllowedName()
  {
    (from mask in Gen.Int[0, 7]
     from text in Gen.OneOf(
         Gen.Const("Alpha"), Gen.Const("Beta"), Gen.Const("Gamma"),
         Gen.Const("alpha"), Gen.Const("BETA"), Gen.Const("0"), GenText)
     select (Allowed: Enum.GetNames<Mode>().Where((_, i) => ((mask >> i) & 1) == 1).ToArray(), Text: text))
      .Sample(sample =>
      {
        Result<Mode> result = ToolArguments.ParseEnum<Mode>("p", sample.Text, sample.Allowed);
        bool isAllowed = sample.Allowed.Contains(sample.Text, StringComparer.Ordinal);
        Assert.Equal(isAllowed, result.IsSuccess);
        if (isAllowed)
        {
          Assert.Equal(Enum.Parse<Mode>(sample.Text), result.Value);
        }
        else
        {
          Assert.Equal(ToolErrorCodes.InvalidParameterValue, result.Error?.Code);
        }
      });
  }

  private static string ObjectOf(IEnumerable<string> keys) =>
      "{" + string.Join(",", keys.Select(key => "\"" + key + "\":1")) + "}";
}
