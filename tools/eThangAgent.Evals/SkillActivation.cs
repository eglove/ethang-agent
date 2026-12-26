using System.Text.Json;
using System.Text.RegularExpressions;
using eThangAgent.ConversationDomain;

namespace eThangAgent.Evals;

/// <summary>Reads the skills a session activated out of the tool calls the model made.
///     <para>A skill is activated by a <c>skill_view</c> call, either as the model's own tool
///     call or through the exec bridge's <c>Tools.Invoke("skill_view", ...)</c> and
///     <c>skill_view(...)</c> forms. Names are returned in call order, deduplicated
///     case-insensitively, and never guessed: a call whose arguments carry no name contributes
///     nothing.</para></summary>
internal static class SkillActivation
{
  /// <summary>The direct tool name a skill is viewed with.</summary>
  private const string SkillViewToolName = "skill_view";

  /// <summary>The exec bridge tool name whose program text can carry a skill_view call.</summary>
  private const string ExecToolName = "exec";

  /// <summary>The exec-bridge form <c>Tools.Invoke("skill_view", new { name = "x" })</c>.</summary>
  private static readonly Regex InvokePattern = new(
      "Tools\\.Invoke\\(\\s*[\"']skill_view[\"']\\s*,\\s*new\\s*\\{[^{}]*?name\\s*=\\s*\"(?<skill>[A-Za-z0-9._-]+)\"",
      RegexOptions.Compiled, TimeSpan.FromSeconds(1));

  /// <summary>The script-global form <c>skill_view(new { name = "x" })</c> or
  ///     <c>skill_view("x")</c>.</summary>
  private static readonly Regex GlobalPattern = new(
      "\\bskill_view\\s*\\(\\s*(?:new\\s*\\{[^{}]*?name\\s*=\\s*\"(?<skill>[A-Za-z0-9._-]+)\"|\"(?<literal>[A-Za-z0-9._-]+)\")",
      RegexOptions.Compiled, TimeSpan.FromSeconds(1));

  /// <summary>The skill names activated in <paramref name="messages"/>, in call order.</summary>
  /// <param name="messages">The conversation's messages.</param>
  public static IReadOnlyList<string> Extract(IEnumerable<Message> messages)
  {
    ArgumentNullException.ThrowIfNull(messages);
    List<string> names = [];
    foreach (Message message in messages)
    {
      if (message.ToolCalls is not { } calls)
      {
        continue;
      }

      foreach (ToolCall call in calls)
      {
        foreach (string name in NamesFrom(call).Where(name => !names.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
          names.Add(name);
        }
      }
    }

    return names;
  }

  /// <summary>The skill names one tool call activated: the call's own name argument when it
  ///     is a direct skill_view call, or every skill_view invocation in an exec program.</summary>
  private static List<string> NamesFrom(ToolCall call) =>
      string.Equals(call.Name, SkillViewToolName, StringComparison.Ordinal)
          ? DirectNames(call)
          : ExecNames(call);

  /// <summary>The name argument of a direct skill_view call, or an empty list.</summary>
  private static List<string> DirectNames(ToolCall call) =>
      StringArgument(call.Arguments, "name") is { } name ? [name] : [];

  /// <summary>Every skill_view invocation in an exec call's program, or an empty list.</summary>
  private static List<string> ExecNames(ToolCall call) =>
      string.Equals(call.Name, ExecToolName, StringComparison.Ordinal)
          && StringArgument(call.Arguments, "program") is { } program
          ? NamesInProgram(program)
          : [];

  /// <summary>Every skill_view invocation in an exec program's text.</summary>
  private static List<string> NamesInProgram(string program) =>
      [.. InvokePattern.Matches(program).Cast<Match>()
          .Concat(GlobalPattern.Matches(program).Cast<Match>())
          .Select(NameOf)
          .Where(name => name.Length > 0)];

  /// <summary>The skill name one regex match captured.</summary>
  private static string NameOf(Match match) =>
      match.Groups["skill"].Success ? match.Groups["skill"].Value : match.Groups["literal"].Value;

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
