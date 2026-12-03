using System.Text.Json;
using eThangAgent.Agent.Application;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>End-to-end proof of the always-on skills listing (skill-routing
///     Phase 2, Task 12): the listing provider is registered at BOTH composition
///     sites — the app container and the remote ChildHost container — so every
///     session prompt carries the budgeted listing block between the skills
///     bootstrap and the persona line. Assertions use the container-resolution
///     form: the composed SystemPrompt is rendered by the production factory
///     open path over the SAME app database the preferences live in. The
///     bootstrap mandate still injects (phase 3 de-mandates it); coexistence
///     here is the intended phase shape.</summary>
[Collection("Desktop E2E")]
[Trait("Category", "Process")]
public class SkillListingE2ETests
{
  private const string ListingHeader = "<available_skills>";
  private const string ListingFooter = "</available_skills>";

  /// <summary>The skills the runtime advertises in one turn's instructions: the block its
  ///     provider writes, or empty when it advertised none.</summary>
  private static string ListingBlock(string prompt)
  {
    int start = prompt.IndexOf(ListingHeader, StringComparison.Ordinal);
    if (start < 0)
    {
      return string.Empty;
    }

    int end = prompt.IndexOf(ListingFooter, start, StringComparison.Ordinal);
    return end < 0 ? prompt[start..] : prompt[start..(end + ListingFooter.Length)];
  }

  // Every built-in name is resolved from the real EmbeddedSkillCatalog at test time
  /// <summary>Asserts the listing sits AFTER the harness's own prompt: the skills bootstrap's
  ///     already-active notice and the 'You are eThang Agent' persona sentence both precede it,
  ///     because the runtime's context providers append to the instructions the session
  ///     rendered rather than replacing them.</summary>
  private static void AssertListingFollowsTheHarnessPrompt(string prompt)
  {
    int bootstrapNotice = prompt.IndexOf("ALREADY ACTIVE", StringComparison.Ordinal);
    int listing = prompt.IndexOf(ListingHeader, StringComparison.Ordinal);
    int persona = prompt.IndexOf("You are eThang Agent", StringComparison.Ordinal);
    Assert.True(bootstrapNotice >= 0, "bootstrap notice missing from the prompt");
    Assert.True(persona >= 0, "persona line missing from the prompt");
    Assert.True(listing > bootstrapNotice,
        $"listing ({listing}) must come after the skills bootstrap ({bootstrapNotice})");
    Assert.True(listing > persona,
        $"listing ({listing}) must come after the persona line ({persona})");
  }

  /// <summary>The instructions one real turn sends to the provider: the runtime's context
  ///     providers advertise into the request, so the prompt the model reads is what the
  ///     provider contributes, not only what the session rendered at open.</summary>
  private static async Task<string> TurnInstructionsAsync(E2E.HostHarness host, string workspaceRoot)
  {
    AgentSessionFactory factory = host.CreateResumeFactory();
    Result<AgentSession> opened = await factory.CreateAsync(
      workspaceRoot, Providers.OpenRouter, ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(opened.IsSuccess);
    AgentSession session = opened.Value;
    try
    {
      session.Services.GetRequiredService<SessionModelPreferences>().ModelIds = [E2E.SessionModel];
      Result<string> sent = await session.Handler
        .Handle(new SendMessageCommand("hi"), ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(sent.IsSuccess, sent.Error?.Message);
      Assert.NotNull(host.Mock.LastChatRequestBody);
      using JsonDocument document = JsonDocument.Parse(host.Mock.LastChatRequestBody);
      return document.RootElement.GetProperty("instructions").GetString()!;
    }
    finally
    {
      await session.Services.DisposeAsync().ConfigureAwait(true);
    }
  }

  [Fact]
  public async Task SystemPrompt_ListingRegistered_ExactHeaderBetweenBootstrapAndPersona()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-ws");
    try
    {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
      await using E2E.HostHarness host = new();
#pragma warning restore CA2007
      host.ClaimHostsForCurrentTest();
      _ = await host.StartAsync(workspaceRoot: ws.FullName).ConfigureAwait(true);

      string prompt = await TurnInstructionsAsync(host, ws.FullName).ConfigureAwait(true);

      Assert.Contains(ListingHeader, prompt, StringComparison.Ordinal);
      AssertListingFollowsTheHarnessPrompt(prompt);
    }
    finally
    {
      ws.Delete(true);
    }
  }

  [Fact]
  public async Task SystemPrompt_ListingContainsEveryBuiltInSkillName()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-builtin");
    try
    {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
      await using E2E.HostHarness host = new();
#pragma warning restore CA2007
      host.ClaimHostsForCurrentTest();
      _ = await host.StartAsync(workspaceRoot: ws.FullName).ConfigureAwait(true);

      string prompt = await TurnInstructionsAsync(host, ws.FullName).ConfigureAwait(true);

      string listing = ListingBlock(prompt);
      Assert.NotEmpty(listing);
      // The plan mandates EVERY listable built-in skill name in the listing: resolve the
      // real embedded catalog and assert each non-manual name appears. Manual built-ins
      // (the commit-style trio) are host-selected and excluded by listing contract.
      EmbeddedSkillCatalog catalog = new();
      Result<IReadOnlyList<SkillDefinition>> builtIns =
        await catalog.ListAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(builtIns.IsSuccess);
      Assert.NotEmpty(builtIns.Value);
      foreach (SkillDefinition skill in builtIns.Value)
      {
        if (skill.Manual)
        {
          // Manual built-ins (commit-style trio) are host-selected: never listed.
          Assert.DoesNotContain(skill.Name, listing, StringComparison.Ordinal);
          continue;
        }

        Assert.Contains(skill.Name, listing, StringComparison.Ordinal);
      }
    }
    finally
    {
      ws.Delete(true);
    }
  }


  [Fact]
  public async Task SystemPrompt_FileSkillAppearsUnderDirectoryHeader()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-file-ws");
    DirectoryInfo skills = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-dir");
    try
    {
      const string fileSkillName = "e2e-file-skill-listing";
      string skillFolder = Path.Combine(skills.FullName, fileSkillName);
      _ = Directory.CreateDirectory(skillFolder);
      string[] skillLines =
      [
        "---",
        $"name: {fileSkillName}",
        "description: File skill listed by the always-on session-start listing.",
        "---",
        "",
        $"Body of the {fileSkillName} file skill.",
        "",
      ];
      await File.WriteAllLinesAsync(Path.Combine(skillFolder, "SKILL.md"), skillLines,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
      await using E2E.HostHarness host = new();
#pragma warning restore CA2007
      host.ClaimHostsForCurrentTest();
      _ = await host.StartAsync(workspaceRoot: ws.FullName).ConfigureAwait(true);

      // The preference is written BEFORE the session opens, exactly the way the
      // settings surface persists it — the workspace key in the SAME app database.
      _ = await host.Store.SetAsync(
        SkillDirectoryPreferences.WorkspaceKey(ws.FullName),
        SkillDirectoryPreferences.Serialize([new SessionFileEntry(skills.FullName, Enabled: true)]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

      string prompt = await TurnInstructionsAsync(host, ws.FullName).ConfigureAwait(true);

      string listing = ListingBlock(prompt);
      Assert.Contains(fileSkillName, listing, StringComparison.Ordinal);
    }
    finally
    {
      ws.Delete(true);
      skills.Delete(true);
    }
  }

  [Fact]
  public async Task SystemPrompt_ManualFileSkill_NeverAppears()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-manual-ws");
    DirectoryInfo skills = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-manual");
    try
    {
      const string manualSkillName = "e2e-manual-file-skill";
      string skillFolder = Path.Combine(skills.FullName, manualSkillName);
      _ = Directory.CreateDirectory(skillFolder);
      string[] skillLines =
      [
        "---",
        $"name: {manualSkillName}",
        "description: Manual file skill excluded from the always-on listing.",
        "disable-model-invocation: true",
        "---",
        "",
        $"Body of the {manualSkillName} manual file skill.",
        "",
      ];
      await File.WriteAllLinesAsync(Path.Combine(skillFolder, "SKILL.md"), skillLines,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
      await using E2E.HostHarness host = new();
#pragma warning restore CA2007
      host.ClaimHostsForCurrentTest();
      _ = await host.StartAsync(workspaceRoot: ws.FullName).ConfigureAwait(true);
      _ = await host.Store.SetAsync(
        SkillDirectoryPreferences.WorkspaceKey(ws.FullName),
        SkillDirectoryPreferences.Serialize([new SessionFileEntry(skills.FullName, Enabled: true)]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

      string prompt = await TurnInstructionsAsync(host, ws.FullName).ConfigureAwait(true);

      Assert.DoesNotContain(manualSkillName, prompt, StringComparison.Ordinal);
    }
    finally
    {
      ws.Delete(true);
      skills.Delete(true);
    }
  }

  [Fact]
  public async Task SecondSession_AfterPreferenceChange_ReflectsNewDirectories()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-change");
    DirectoryInfo first = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-first");
    DirectoryInfo second = TestTempRoot.CreateDirectory("ethang-e2e-skilllist-second");
    try
    {
      WriteFileSkill(first.FullName, "e2e-first-dir-skill");
      WriteFileSkill(second.FullName, "e2e-second-dir-skill");

#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
      await using E2E.HostHarness host = new();
#pragma warning restore CA2007
      host.ClaimHostsForCurrentTest();
      _ = await host.StartAsync(workspaceRoot: ws.FullName).ConfigureAwait(true);
      _ = await host.Store.SetAsync(
        SkillDirectoryPreferences.WorkspaceKey(ws.FullName),
        SkillDirectoryPreferences.Serialize([new SessionFileEntry(first.FullName, Enabled: true)]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

      string firstPrompt = await TurnInstructionsAsync(host, ws.FullName).ConfigureAwait(true);
      Assert.Contains("e2e-first-dir-skill", firstPrompt, StringComparison.Ordinal);
      Assert.DoesNotContain("e2e-second-dir-skill", firstPrompt, StringComparison.Ordinal);

      // The SECOND session opens only after the preference change: the fresh
      // container resolves the NEW directory list (stale-container failure mode).
      _ = await host.Store.SetAsync(
        SkillDirectoryPreferences.WorkspaceKey(ws.FullName),
        SkillDirectoryPreferences.Serialize([new SessionFileEntry(second.FullName, Enabled: true)]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

      string secondPrompt = await TurnInstructionsAsync(host, ws.FullName).ConfigureAwait(true);
      Assert.Contains("e2e-second-dir-skill", secondPrompt, StringComparison.Ordinal);
      Assert.DoesNotContain("e2e-first-dir-skill", secondPrompt, StringComparison.Ordinal);
    }
    finally
    {
      ws.Delete(true);
      first.Delete(true);
      second.Delete(true);
    }
  }

  private static void WriteFileSkill(string directory, string name)
  {
    string skillFolder = Path.Combine(directory, name);
    _ = Directory.CreateDirectory(skillFolder);
    string[] skillLines =
    [
      "---",
      $"name: {name}",
      $"description: {name} listed from its configured directory.",
      "---",
      "",
      $"Body of the {name} file skill.",
      "",
    ];
    File.WriteAllLines(Path.Combine(skillFolder, "SKILL.md"), skillLines);
  }
}
