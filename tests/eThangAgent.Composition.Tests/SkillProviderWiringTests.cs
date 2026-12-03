using System.Text;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.Composition.Tests;

/// <summary>The skill surface a turn actually carries: the provider's own tools, the system
///     prompt it advertises into, and the load path a model takes to read a skill.
///     <para>THE APPROVAL GATE IS THE FAILURE THIS CLASS EXISTS FOR. The runtime gates
///     load_skill behind an approval prompt by default, and with no approval surface wired a
///     gated call returns EMPTY text with no error - the model loads a skill and reads nothing.
///     The tool names are asserted exactly, so a default that reappears fails here.</para>
///     <para>NO SKILL DIRECTORIES MEANS NO CHANGE: the provider contributes nothing, so the
///     request carries the harness prompt and the advertised tool surface and nothing else.
///     </para></summary>
public sealed class SkillProviderWiringTests : IDisposable
{
  private const string SkillFileName = "SKILL.md";
  private const string HarnessPrompt = "BASE-INSTRUCTIONS";

  /// <summary>A built-in skill the embedded catalog marks manual.</summary>
  private const string ManualBuiltInName = "commit-style-conventional";
  private const string SkillListArguments = /*lang=json,strict*/ "{\"timeoutSeconds\":30}";

  private readonly string _root = Path.Combine(TestTempRoot.Root,
      "ethang-skillwiring-" + Guid.NewGuid().ToString("N"));

  public SkillProviderWiringTests() => _ = Directory.CreateDirectory(_root);

  public void Dispose()
  {
    if (Directory.Exists(_root))
    {
      Directory.Delete(_root, recursive: true);
    }
  }

  /// <summary>The runtime's three skill tools, and nothing else, arrive alongside the turn's
  ///     own tools.</summary>
  [Fact]
  public async Task SkillsEnabledTurn_AdvertisesExactlyTheProvidersThreeTools()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");

    Turn turn = await RunAsync([_root], script: []);

    Assert.Equal(
        ["exec", "load_skill", "read_skill_resource", "run_skill_script"],
        turn.FirstCall.ToolNames);
  }

  /// <summary>The skill's name and description are in the system prompt the model reads, and
  ///     the harness's own prompt is still there ahead of them.</summary>
  [Fact]
  public async Task SkillsEnabledTurn_AdvertisesTheSkillInTheSystemPrompt()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");

    Turn turn = await RunAsync([_root], script: []);

    Assert.StartsWith(HarnessPrompt, turn.FirstCall.Instructions, StringComparison.Ordinal);
    Assert.Contains("release-notes", turn.FirstCall.Instructions, StringComparison.Ordinal);
    Assert.Contains("Write release notes for a shipped change.", turn.FirstCall.Instructions,
        StringComparison.Ordinal);
  }

  /// <summary>load_skill with the schema's own parameter name returns the skill's body, which
  ///     is the whole point of the gate being open.</summary>
  [Fact]
  public async Task LoadSkill_WithTheSchemasParameterName_ReturnsTheBody()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");
    ChatMessage call = CallSkill("c1", "load_skill",
        new Dictionary<string, object?> { ["skillName"] = "release-notes" });

    Turn turn = await RunAsync([_root], script: [call, Answer("done")]);

    Assert.Contains("THE-BODY-TEXT", turn.ToolResults, StringComparison.Ordinal);
  }

  /// <summary>The documented-but-wrong spelling is reported to the model as an argument
  ///     failure rather than papered over, so the model corrects itself instead of reading an
  ///     empty skill.</summary>
  [Fact]
  public async Task LoadSkill_WithTheDocumentedSpelling_IsReportedAsAnArgumentFailure()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");
    ChatMessage call = CallSkill("c1", "load_skill",
        new Dictionary<string, object?> { ["skill_name"] = "release-notes" });

    Turn turn = await RunAsync([_root], script: [call, Answer("done")]);

    Assert.DoesNotContain("THE-BODY-TEXT", turn.ToolResults, StringComparison.Ordinal);
    Assert.Contains("Error", turn.ToolResults, StringComparison.Ordinal);
  }

  /// <summary>No skill directories configured: the built-in skills still ship with the
  ///     harness, so the request carries them and the provider's three tools. A build with no
  ///     provider at all carries neither.</summary>
  [Fact]
  public async Task NoSkillDirectories_AdvertisesTheBuiltInsAndNothingElse()
  {
    Turn withProvider = await RunAsync([], script: []);
    Turn withoutProvider = await RunAsync(null, script: []);

    Assert.DoesNotContain("available_skills", withoutProvider.FirstCall.Instructions,
        StringComparison.Ordinal);
    Assert.Equal(["exec"], withoutProvider.FirstCall.ToolNames);
    Assert.Contains("using-skills", withProvider.FirstCall.Instructions, StringComparison.Ordinal);
    Assert.DoesNotContain(ManualBuiltInName, withProvider.FirstCall.Instructions,
        StringComparison.Ordinal);
  }

  /// <summary>A built-in skill marked <c>disable-model-invocation</c> is host-selected, so it is
  ///     never advertised: listing it would invite the model to invoke what only the user may.
  ///     </summary>
  [Fact]
  public async Task ManualBuiltIn_IsNeverAdvertised()
  {
    Turn turn = await RunAsync([], script: []);

    Assert.DoesNotContain(ManualBuiltInName, turn.FirstCall.Instructions, StringComparison.Ordinal);
  }

  /// <summary>A directory holding two skills, one of which has no frontmatter: one is
  ///     advertised and discovery does not throw.</summary>
  [Fact]
  public async Task DirectoryHoldingOneMalformedSkill_AdvertisesTheOther()
  {
    WriteSkill(Path.Combine(_root, "good-skill"), "good-skill", "A well-formed skill.");
    WriteRaw(Path.Combine(_root, "no-frontmatter"), "just a body");

    Turn turn = await RunAsync([_root], script: []);

    Assert.Contains("good-skill", turn.FirstCall.Instructions, StringComparison.Ordinal);
    Assert.DoesNotContain("no-frontmatter", turn.FirstCall.Instructions, StringComparison.Ordinal);
  }

  /// <summary>Two directories holding a skill of the same name: the first configured
  ///     directory wins and the duplicate is not advertised twice.</summary>
  [Fact]
  public async Task TwoDirectoriesHoldingTheSameName_AdvertiseItOnceFromTheFirst()
  {
    string first = Path.Combine(_root, "first");
    string second = Path.Combine(_root, "second");
    WriteSkill(Path.Combine(first, "shared"), "shared", "The first directory's copy.");
    WriteSkill(Path.Combine(second, "shared"), "shared", "The second directory's copy.");

    Turn turn = await RunAsync([first, second], script: []);

    // The advertisement lists a name once, with the first configured directory's description.
    string instructions = turn.FirstCall.Instructions ?? string.Empty;
    Assert.Equal(1, CountOccurrences(instructions, "<name>shared</name>"));
    // The description is XML-escaped by the runtime, so the apostrophe reads as &apos;.
    Assert.Contains("The first directory&apos;s copy.", instructions, StringComparison.Ordinal);
    Assert.DoesNotContain("The second directory&apos;s copy.", instructions, StringComparison.Ordinal);
  }

  /// <summary>skill_list reads the catalog, which reads the same directories the provider
  ///     advertises from: the names, sources and versions it reports are the files' own.
  ///     </summary>
  [Fact]
  public async Task SkillList_ReportsTheSameSkillsTheProviderAdvertises()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");
    SkillListTool tool = new(CatalogOver(_root));

    ToolResult listed = await tool.ExecuteAsync(
        new RawToolInput("skill_list", SkillListArguments),
        TestContext.Current.CancellationToken);

    Assert.Contains("release-notes", listed.Content, StringComparison.Ordinal);
    Assert.Contains("file v1", listed.Content, StringComparison.Ordinal);
    Assert.Contains("Write release notes for a shipped change.", listed.Content,
        StringComparison.Ordinal);
  }

  private static int CountOccurrences(string text, string value)
  {
    int count = 0;
    for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0;
        index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
    {
      count++;
    }

    return count;
  }

  private static ChatMessage Answer(string text) => new(ChatRole.Assistant, text);

  private static ChatMessage CallSkill(string callId, string name,
      Dictionary<string, object?> arguments) =>
      new(ChatRole.Assistant, [new FunctionCallContent(callId, name, arguments)]);

  /// <summary>The catalog the skill tools read, over the same directories the provider
  ///     advertises from.</summary>
  private static CompositeSkillCatalog CatalogOver(params string[] directories) =>
      new(new EmbeddedSkillCatalog(), new MafSkillCatalogSource(),
          [.. directories.Select(path => new SkillDirectory(path, SkillDirectoryScope.Global))]);

  private static void WriteSkill(string folder, string name, string description) =>
      WriteRaw(folder, $"---\nname: {name}\ndescription: {description}\n---\n\nTHE-BODY-TEXT\n");

  private static void WriteRaw(string folder, string text)
  {
    _ = Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, SkillFileName), text);
  }

  /// <summary>Runs one turn through a real agent over a scripted model, with the skill
  ///     provider attached exactly as the composition attaches it.</summary>
  private static async Task<Turn> RunAsync(IReadOnlyList<string>? directories,
      IReadOnlyList<ChatMessage> script)
  {
    using ScriptedClient client = new(script);
    IReadOnlyList<AIContextProvider>? providers = directories is null
        ? null
        : [SkillProviders.Create(directories)];
    ChatClientAgentOptions options = new()
    {
      Name = "skills",
      ChatOptions = new ChatOptions
      {
        Instructions = HarnessPrompt,
        Tools = [AIFunctionFactory.Create((string path) => "stub", "exec")],
      },
    };
    if (providers is { Count: > 0 })
    {
      options.AIContextProviders = providers;
    }

    ChatClientAgent agent = new(client, options);
    Microsoft.Agents.AI.AgentSession session = await agent
        .CreateSessionAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    await foreach (AgentResponseUpdate update in agent
        .RunStreamingAsync([new ChatMessage(ChatRole.User, "go")], session,
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true))
    {
      _ = update;
    }

    return new Turn(client.Calls, client.ToolResults());
  }

  private sealed record Turn(IReadOnlyList<ModelCall> Calls, string ToolResults)
  {
    public ModelCall FirstCall => Calls[0];
  }

  private sealed record ModelCall(string? Instructions, IReadOnlyList<string> ToolNames);

  /// <summary>A model that answers from a script and records every request it was handed.
  ///     </summary>
  private sealed class ScriptedClient(IReadOnlyList<ChatMessage> script) : IChatClient
  {
    private readonly Queue<ChatMessage> _script = new(script);

    public List<ModelCall> Calls { get; } = [];

    public List<ChatMessage> Seen { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(Respond(messages, options));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
      foreach (ChatResponseUpdate update in Respond(messages, options).ToChatResponseUpdates())
      {
        yield return update;
        await Task.CompletedTask.ConfigureAwait(false);
      }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(IChatClient) ? this : null;

    public void Dispose()
    {
    }

    /// <summary>Every tool result the model was shown, concatenated in order.</summary>
    public string ToolResults()
    {
      StringBuilder text = new();
      foreach (ChatMessage message in Seen.Where(m => m.Role == ChatRole.Tool))
      {
        foreach (FunctionResultContent result in message.Contents.OfType<FunctionResultContent>())
        {
          _ = text.Append(result.Result?.ToString()).Append('\n');
        }
      }

      return text.ToString();
    }

    private ChatResponse Respond(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
      List<ChatMessage> list = [.. messages];
      Seen.AddRange(list);
      Calls.Add(new ModelCall(options?.Instructions,
          [.. (options?.Tools ?? []).Select(tool => tool.Name)]));
      return new ChatResponse(_script.Count > 0
          ? _script.Dequeue()
          : new ChatMessage(ChatRole.Assistant, "answer"));
    }
  }
}
