using System.Text.Json;
using eThangAgent.ConversationDomain;

namespace eThangAgent.Evals.Tests;

/// <summary>The exec programs a session ran are read out of its tool calls, and each program's
///     capability actions and search use are read out of the program text: both dispatch
///     spellings count, and the script-local meta-methods are never counted as actions.</summary>
public class ToolSearchTests
{
  private static Message Assistant(params ToolCall[] calls) =>
      new(Role.Assistant, string.Empty, DateTimeOffset.UtcNow, ToolCalls: calls);

  private static string ExecArguments(string program) =>
      JsonSerializer.Serialize(new { timeoutSeconds = 120, title = "t", program });

  [Fact]
  public void Programs_ExtractsOnlyExecPrograms_InCallOrder()
  {
    Message message = Assistant(
        new ToolCall("c1", "exec", ExecArguments("return 1;")),
        new ToolCall("c2", "skill_view", /*lang=json,strict*/ "{\"name\":\"plan\"}"),
        new ToolCall("c3", "exec", ExecArguments("return 2;")));

    Assert.Equal(["return 1;", "return 2;"], ToolSearch.Programs([message]));
  }

  [Fact]
  public void Programs_MalformedArguments_YieldNothing_AndDoNotThrow()
  {
    Message message = Assistant(new ToolCall("c1", "exec", "not json at all"));

    Assert.Empty(ToolSearch.Programs([message]));
  }

  [Fact]
  public void InvokedActions_RecognisesBothDispatchForms_AndSkipsScriptLocals()
  {
    const string program =
        "var found = Tools.Search(\"delete a file\"); " +
        "var how = Tools.Describe(\"edit\"); " +
        "var text = Tools.read(new { path = \"a.txt\" }); " +
        "var out1 = Tools.Invoke(\"git_commit\", new { message = \"x\" }); " +
        "var out2 = Tools.Require(Tools.Invoke(\"state.set\", new { key = \"k\" })); " +
        "return Tools.List();";

    Assert.Equal(["read", "git_commit", "state.set"], ToolSearch.InvokedActions(program));
  }

  [Fact]
  public void UsesSearch_DetectsBothSearchSpellings_AndNothingElse()
  {
    Assert.True(ToolSearch.UsesSearch("var found = Tools.Search(\"web search\");"));
    Assert.True(ToolSearch.UsesSearch("var found = Tools.Invoke(\"Search\", new { query = \"web\" });"));
    Assert.False(ToolSearch.UsesSearch("var how = Tools.Describe(\"web_search\");"));
    Assert.False(ToolSearch.UsesSearch("return Tools.web_search(new { query = \"x\" });"));
  }

  [Fact]
  public void InvokedActions_RepeatedActionInOneProgram_IsNamedOnce()
  {
    const string program =
        "var a = Tools.read(new { path = \"a\" }); var b = Tools.Invoke(\"read\", new { path = \"b\" });";

    Assert.Equal(["read"], ToolSearch.InvokedActions(program));
  }

  [Fact]
  public void PromptSet_ParsesTheShippedToolSearchPrompts()
  {
    string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tool-search-prompts.json"));
    List<ToolSearchPrompt> prompts = ToolSearchPromptSet.Parse(json);

    Assert.NotEmpty(prompts);
    Assert.All(prompts, p =>
    {
      Assert.False(string.IsNullOrWhiteSpace(p.Id));
      Assert.False(string.IsNullOrWhiteSpace(p.Prompt));
      Assert.NotEmpty(p.ExpectedActions);
    });
    Assert.Contains(prompts, p => p.RequireSearch);
    Assert.Contains(prompts, p => !p.RequireSearch);
  }

  [Fact]
  public void PromptSet_TrySelect_RefusesAnUnknownId()
  {
    List<ToolSearchPrompt> prompts = [new("TS1", "p", ["read"], RequireSearch: true)];

    Assert.False(ToolSearchPromptSet.TrySelect(prompts, ["TS9"], out _, out string? error));
    Assert.Contains("TS9", error, StringComparison.Ordinal);
    Assert.True(ToolSearchPromptSet.TrySelect(prompts, [], out List<ToolSearchPrompt> all, out _));
    _ = Assert.Single(all);
  }
}
