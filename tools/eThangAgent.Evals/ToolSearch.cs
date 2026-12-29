using System.Text.Json;
using System.Text.RegularExpressions;
using eThangAgent.ConversationDomain;

namespace eThangAgent.Evals;

/// <summary>Reads the exec programs a session ran out of its tool calls, and reads what those
///     programs did: which capability actions they invoked and whether they searched for a tool
///     first. Recognises both dispatch spellings (<c>Tools.&lt;name&gt;(</c> and
///     <c>Tools.Invoke("&lt;name&gt;"</c>) and skips the script-local meta-methods
///     (Search, Describe, List, Require, Invoke), which are not capability actions.</summary>
internal static class ToolSearch
{
  /// <summary>The search meta-method's name.</summary>
  public const string SearchMethod = "Search";

  /// <summary>The exec tool's name.</summary>
  private const string ExecToolName = "exec";

  /// <summary>The script-local meta-methods that are not capability actions.</summary>
  public static readonly IReadOnlyList<string> Locals =
      ["Search", "Describe", "List", "Require", "Invoke"];

  /// <summary>The generic dispatch form: <c>Tools.Invoke("name", ...)</c>.</summary>
  private static readonly Regex InvokeForm = new(
      "Tools\\.Invoke\\(\\s*[\"'](?<name>[A-Za-z_][A-Za-z0-9_.]*)[\"']",
      RegexOptions.Compiled, TimeSpan.FromSeconds(1));

  /// <summary>The method form: <c>Tools.name(...)</c>.</summary>
  private static readonly Regex MethodForm = new(
      "Tools\\.(?<name>[A-Za-z_][A-Za-z0-9_]*)\\s*\\(",
      RegexOptions.Compiled, TimeSpan.FromSeconds(1));

  /// <summary>Every exec program the conversation's tool calls ran, in call order.</summary>
  /// <param name="messages">The conversation's messages.</param>
  public static IReadOnlyList<string> Programs(IEnumerable<Message> messages)
  {
    ArgumentNullException.ThrowIfNull(messages);
    List<string> programs = [];
    foreach (Message message in messages)
    {
      if (message.ToolCalls is not { } calls)
      {
        continue;
      }

      foreach (ToolCall call in calls)
      {
        if (string.Equals(call.Name, ExecToolName, StringComparison.Ordinal)
            && StringArgument(call.Arguments, "program") is { Length: > 0 } program)
        {
          programs.Add(program);
        }
      }
    }

    return programs;
  }

  /// <summary>The capability action names one exec program invoked, in text order, without
  ///     the script-local meta-methods and without duplicates.</summary>
  /// <param name="program">The exec program text.</param>
  public static IReadOnlyList<string> InvokedActions(string program)
  {
    ArgumentNullException.ThrowIfNull(program);
    List<string> names = [];
    foreach (Match match in InvokeForm.Matches(program).Cast<Match>()
        .Concat(MethodForm.Matches(program).Cast<Match>())
        .OrderBy(match => match.Index))
    {
      string name = match.Groups["name"].Value;
      if (!Locals.Contains(name, StringComparer.Ordinal) && !names.Contains(name, StringComparer.Ordinal))
      {
        names.Add(name);
      }
    }

    return names;
  }

  /// <summary>True when one exec program called the search meta-method in either form.
  ///     </summary>
  /// <param name="program">The exec program text.</param>
  public static bool UsesSearch(string program)
  {
    ArgumentNullException.ThrowIfNull(program);
    return InvokeForm.Matches(program).Cast<Match>()
        .Concat(MethodForm.Matches(program).Cast<Match>())
        .Any(match => string.Equals(match.Groups["name"].Value, SearchMethod, StringComparison.Ordinal));
  }

  /// <summary>One string member of a JSON object, or null when the text is not a JSON object
  ///     or the member is absent or not a string.</summary>
  private static string? StringArgument(string arguments, string member)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(arguments);
      return document.RootElement.ValueKind == JsonValueKind.Object
          && document.RootElement.TryGetProperty(member, out JsonElement value)
          && value.ValueKind == JsonValueKind.String
          ? value.GetString()
          : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }
}
