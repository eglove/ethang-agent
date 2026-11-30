using System.Text.Json;
using System.Text.Json.Serialization;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain;

/// <summary>What kind of provider call a usage row records (issue #22): the closed set has
///     one member, <c>main_loop</c> — every provider call an agent makes is an iteration of
///     its own loop.
///     <para>A NULL class reads as <see cref="MainLoop"/> — every row written before the
///     class existed came from the loop, so null has exactly one correct meaning. That
///     rule is applied at the parse boundary (<see cref="FromWire"/>), which is where a
///     legacy payload's absent member arrives.</para>
///     <para>Strictness: the type cannot hold an unknown class, and
///     <see cref="FromWire"/> answers an unknown one with a domain error rather than
///     coercing it — a rejected record is a DROPPED record, which the recording site
///     counts and surfaces (issue #23) instead of swallowing.</para>
///     <para>A RETIRED WIRE NAME STILL READS. Rows persisted while the set had a second
///     member carry <c>compaction</c>, and a rejected record is a dropped record, so that
///     name resolves to <see cref="MainLoop"/> — the only class the set still has.</para></summary>
[JsonConverter(typeof(Converter))]
public sealed record UsageCallClass
{
  /// <summary>The wire name of a main-loop provider call: the class of every row written
  ///     before classes existed, and of every ordinary iteration.</summary>
  public const string MainLoopWire = "main_loop";

  /// <summary>The wire name a retired second class was persisted under. Read-only: nothing
  ///     writes it any more, and <see cref="FromWire"/> maps it to <see cref="MainLoop"/>.</summary>
  private const string RetiredCompactionWire = "compaction";

  /// <summary>An ordinary agent-loop provider call.</summary>
  public static UsageCallClass MainLoop { get; } = new(MainLoopWire);

  private UsageCallClass(string wireName) => WireName = wireName;

  /// <summary>The class's persisted name (<c>main_loop</c>).</summary>
  public string WireName { get; }

  /// <summary>Resolves a persisted class name: an absent name (a row written before the
  ///     class existed) and the retired <c>compaction</c> name both read as
  ///     <see cref="MainLoop"/>, and anything else is a named domain error — never
  ///     silently coerced to a valid class.</summary>
  public static Result<UsageCallClass> FromWire(string? wireName) => wireName switch
  {
    null or MainLoopWire or RetiredCompactionWire => Result.Success(MainLoop),
    _ => Result.Failure<UsageCallClass>(new DomainError("InvalidCallClass",
        $"Unknown usage call class '{wireName}'; expected one of: {MainLoopWire}.")),
  };

  public override string ToString() => WireName;

  /// <summary>Reads and writes the class as its bare wire name. An unknown persisted name
  ///     is an infrastructure fault (corrupt stored data), never a silent coercion.</summary>
  // Named decision (CA1034): the converter nests inside the type it serializes by pinned
  // design — one converter travels with its wire shape.
#pragma warning disable CA1034 // Do not nest type
  public sealed class Converter : JsonConverter<UsageCallClass>
  {
    public override UsageCallClass Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
      string? wireName = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
      Result<UsageCallClass> parsed = FromWire(wireName);
      return parsed.IsSuccess
          ? parsed.Value
          : throw new JsonException(parsed.Error.Message);
    }

    public override void Write(Utf8JsonWriter writer, UsageCallClass value, JsonSerializerOptions options)
    {
      ArgumentNullException.ThrowIfNull(writer);
      ArgumentNullException.ThrowIfNull(value);
      writer.WriteStringValue(value.WireName);
    }
  }
#pragma warning restore CA1034 // Do not nest type
}
