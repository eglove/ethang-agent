using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

public partial class EmbeddedSkillCatalogTests
{
  private readonly EmbeddedSkillCatalog _catalog = new();

  private static readonly string[] ExpectedNames =
  [
      "commit-style-conventional", "commit-style-gitmoji",
        "commit-style-none", "dispatching-parallel-agents", "exec-guide",
        "experiment-driven-development",
        "finishing-a-development-branch", "hooks", "plan", "property-based-testing",
        "receiving-code-review", "requesting-code-review", "reviewing-workflows", "scientific-method",
        "systematic-debugging",
        "test-driven-development", "using-git-worktrees", "using-skills",
        "verification-before-completion", "workspace-ui", "writing-workflows",
    ];

  [Fact]
  public async Task Lists_EveryBuiltInSkill_WithMetadata()
  {
    Result<IReadOnlyList<SkillDefinition>> r = await _catalog.ListAsync(TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string[] names = [.. r.Value.Select(s => s.Name).OrderBy(n => n)];
    Assert.Equal(ExpectedNames, names);
    Assert.All(r.Value, s =>
    {
      Assert.Equal(SkillSource.BuiltIn, s.Source);
      Assert.Equal(1, s.Version);
      Assert.False(string.IsNullOrWhiteSpace(s.Description));
    });
  }

  [Fact]
  public async Task Get_ReturnsVerbatimBody_AfterFrontmatterSplit()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("plan", ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;
    // Body preserved verbatim after frontmatter split: the frontmatter is gone and the
    // skill's own prose survives intact. The opening is pinned positionally, so a leaked
    // fence, a leaked key, or a shifted first line all fail here rather than passing
    // because the prose merely appears somewhere.
    Assert.StartsWith("This is the observation leg of the scientific loop", body, StringComparison.Ordinal);
    Assert.False(body.StartsWith("---", StringComparison.Ordinal), "frontmatter fence leaked into the body");
    Assert.DoesNotContain("description:", body, StringComparison.Ordinal);
    Assert.DoesNotContain("name: plan", body, StringComparison.Ordinal);
    Assert.Contains("Before starting work, present the user with what you will do. Then stop.", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Sdd_Requires_WatchedRed_Evidence_And_Tdd_Skill_Captures_It()
  {
    // Grand plan: watched-RED is unverifiable downstream — every SDD implementer
    // report must carry a RED-transcript artifact (command + failing output
    // verbatim), the task reviewer audits it, and the TDD skill's checklist
    // tells the implementer to capture it.
    Result<SkillDefinition> sdd = await _catalog.GetAsync("experiment-driven-development", ct: TestContext.Current.CancellationToken);
    Assert.True(sdd.IsSuccess);
    Assert.Contains("RED transcript", sdd.Value.Body, StringComparison.Ordinal);
    Assert.Contains("exact test command", sdd.Value.Body, StringComparison.Ordinal);
    Assert.Contains("Audit the RED transcript", sdd.Value.Body, StringComparison.Ordinal);

    Result<SkillDefinition> tdd = await _catalog.GetAsync("test-driven-development", ct: TestContext.Current.CancellationToken);
    Assert.True(tdd.IsSuccess);
    Assert.Contains("RED transcript", tdd.Value.Body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheRecordContract_Carries_ExecutableLedgerRequirements_InItsOwnSections()
  {
    // The ledger only binds a claim to evidence if the flow's own contract makes the
    // implementer record a prediction before experimenting and a verdict after, and makes
    // the review audit the ledger instead of trusting the report's prose.
    //
    // THE CONTAINER CHANGED, THE REQUIREMENT DID NOT (issue #308). A chain step's brief is
    // rendered by the harness, so there is no per-task dispatch template to fill in any more;
    // what a step's session owes the record is stated in the skill instead. Every assertion
    // below is still scoped to the SECTION that must carry it, because a body-wide IndexOf
    // cannot tell "inside the contract block" from "inside the example workflow", so a moved
    // block would still pass.
    Result<SkillDefinition> r = await _catalog.GetAsync("experiment-driven-development", ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;

    string contract = FencedSection(body, "## What a node's session owes the record");
    // The tool's real parameter names, in backticks: it rejects unknown keys strictly, so a
    // described parameter invites {"reason": ...} and an InvalidParameterValue.
    string ledger = Section(body, "### The ledger is workflow scope");
    Assert.Contains("`slug`", ledger, StringComparison.Ordinal);
    Assert.Contains("`id`", ledger, StringComparison.Ordinal);
    Assert.Contains("`text`", ledger, StringComparison.Ordinal);
    Assert.Contains("`falsifiedBy`", ledger, StringComparison.Ordinal);
    Assert.Contains("record-hypothesis", ledger, StringComparison.Ordinal);
    Assert.Contains("record-prediction", ledger, StringComparison.Ordinal);
    Assert.Contains("record-verdict", ledger, StringComparison.Ordinal);
    Assert.Contains("record-skip", ledger, StringComparison.Ordinal);
    // A skip is a ledger record carrying an id, never a free-text reason: a report-only skip
    // leaves the ledger empty, and the finish gate reads empty as satisfied.
    Assert.Contains("skip <id> — <reason>", contract, StringComparison.Ordinal);
    Assert.Contains("VERDICT:", contract, StringComparison.Ordinal);
    Assert.Contains("RED:", contract, StringComparison.Ordinal);
    // Ordering inside the contract: the RED line before the VERDICT line, so a reader checking
    // the TDD claim reads the evidence before the conclusion.
    Assert.True(contract.IndexOf("RED:", StringComparison.Ordinal) <
        contract.IndexOf("VERDICT:", StringComparison.Ordinal),
        "the VERDICT line must follow the RED line in the returned contract");

    // Three numbered items mean three verdicts, and the ledger audit names the count the finish
    // gate keys off, so a claimed skip and an open prediction are both caught rather than
    // trusted.
    string audit = Section(body, "## What a node's session owes the record");
    Assert.Contains("LEDGER AUDIT", audit, StringComparison.Ordinal);
    Assert.Contains("NEEDS_CONTEXT, not a pass", audit, StringComparison.Ordinal);
    Assert.Contains("open-prediction count", audit, StringComparison.Ordinal);
    Assert.Contains("1. **SPEC COMPLIANCE**", audit, StringComparison.Ordinal);
    Assert.Contains("2. **TASK QUALITY**", audit, StringComparison.Ordinal);
    Assert.Contains("3. **LEDGER AUDIT**", audit, StringComparison.Ordinal);
    Assert.True(audit.IndexOf("3. **LEDGER AUDIT**", StringComparison.Ordinal) >
        audit.IndexOf("2. **TASK QUALITY**", StringComparison.Ordinal),
        "the ledger audit must follow the task-quality item");
  }

  /// <summary>Issue #315: the privacy rule is RESTATED to match the behaviour, and the rule
  ///     lives in a named section a rewrite can find.
  ///     <para>WHY THIS IS A TEST AND NOT A COMMENT: the rule's citation names a file and a
  ///     section, and a citation nothing checks is a citation that points at prose that no
  ///     longer says this. Scoping every assertion to the section is what makes the test fail
  ///     when the rule is relocated or quietly softened, instead of passing because the words
  ///     survive somewhere else in the file.</para></summary>
  [Fact]
  public async Task ThePrivacyRule_IsRestated_AndNamesWhereItLives()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("experiment-driven-development",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string ledger = Section(r.Value.Body, "### The ledger is workflow scope");

    // The restatement: refutations are readable across chains, conclusions are not. The old
    // sentence claimed another chain's keys were never yours to read OR WRITE, which the
    // shared refutations namespace now contradicts — so the contradiction is what this pins.
    Assert.Contains("do not wander into another workflow's work", ledger, StringComparison.Ordinal);
    Assert.Contains("What IS yours to read is\nevery REFUTATION", ledger, StringComparison.Ordinal);
    Assert.Contains("`refutations/` namespace", ledger, StringComparison.Ordinal);
    Assert.DoesNotContain("another workflow's keys are never yours to read or write", ledger,
        StringComparison.Ordinal);

    // The section is the durable pointer: a bare line number would be stale by the next
    // paragraph.
    Assert.Contains("### The ledger is workflow scope", ledger, StringComparison.Ordinal);
  }

  /// <summary>The refutations namespace is readable across plans, and the skill that names it says
  ///     to search it before starting rather than rediscovering what was already disproved.</summary>
  [Fact]
  public async Task TheExperimentSkill_SaysRefutationsAreWorkspaceScope_AndToSearchFirst()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("experiment-driven-development",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;

    Assert.Contains("`refutations/` namespace", body, StringComparison.Ordinal);
    Assert.Contains("search it with `state.find`", body, StringComparison.OrdinalIgnoreCase);
    // It must NOT tell a session to write the namespace by hand: the tool writes it.
    Assert.Contains("never write to it by hand", body, StringComparison.Ordinal);
  }

  /// <summary>The two non-implementation roles are DISTINCT jobs, and the skill that names them
  ///     says so: refine makes a plan executable and returns no verdict, review judges built work
  ///     and returns a pass or a fail. Collapsing them into one word is what deleted the review
  ///     role, and a skill that describes only one of them leaves a session unable to tell which
  ///     it holds.
  ///     <para>THE SCOPING IS THE POINT: a body-wide search would pass with the distinction stated
  ///     anywhere, including in a paragraph about something else.</para></summary>
  [Fact]
  public async Task TheExperimentSkill_DistinguishesRefineFromReview()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("experiment-driven-development",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;

    Assert.Contains("`refine` makes the", body, StringComparison.Ordinal);
    Assert.Contains("`review` judges the IMPLEMENTATION", body, StringComparison.Ordinal);
    // Refine returns nothing; review does. The two sentences that make the roles distinguishable.
    Assert.Contains("returns no verdict", body, StringComparison.Ordinal);
    Assert.Contains("A REVIEW NODE ALWAYS LAUNCHES A NEW AGENT", body, StringComparison.Ordinal);
  }

  /// <summary>The reviewer's own skill states a verdict a reviewer can actually record: the
  ///     implementation review is pass or fail, and the session that produces it is a fresh one.
  ///     <para>A SKILL THAT NAMES A RETIRED TOOL is worse than a silent one: the session follows
  ///     it and the call fails.</para></summary>
  [Fact]
  public async Task TheCodeReviewSkill_RecordsPassOrFailThroughTheToolThatExists()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("requesting-code-review",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;

    Assert.Contains("verdict: pass | fail", body, StringComparison.Ordinal);
    Assert.Contains("A review step always launches", body, StringComparison.Ordinal);
    // The plan-review tool records a PLAN verdict, which is a different judgment.
    Assert.Contains("Workflow work is a different role", body, StringComparison.Ordinal);
    Assert.DoesNotContain("deny", body, StringComparison.Ordinal);
    Assert.DoesNotContain("approve-with-conditions", body, StringComparison.Ordinal);
  }

  /// <summary>A review judges work that has landed, so the skill that splits work across
  ///     sessions says a review always launches a new agent rather than being folded into the
  ///     session that did the work.</summary>
  [Fact]
  public async Task TheDispatchingSkill_SaysAReviewAlwaysLaunchesANewAgent()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("dispatching-parallel-agents",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);

    Assert.Contains("A review step always launches a new agent", r.Value.Body, StringComparison.Ordinal);
  }

  [GeneratedRegex("`([a-z][a-z0-9]*(?:-[a-z0-9]+)*)`")]
  private static partial Regex BacktickedSkillName();

  /// <summary>The text of one <c>##</c> section, from its heading to the next one, so an
  ///     assertion cannot be satisfied by prose in another section.</summary>
  private static string Section(string body, string heading)
  {
    int start = body.IndexOf(heading, StringComparison.Ordinal);
    Assert.True(start >= 0, $"missing section '{heading}'");
    int next = body.IndexOf("\n## ", start + heading.Length, StringComparison.Ordinal);
    return next < 0 ? body[start..] : body[start..next];
  }

  /// <summary>The fenced <c>text</c> block under a heading, fences excluded, so an
  ///     assertion cannot be satisfied by prose in another section.</summary>
  private static string FencedSection(string body, string heading)
  {
    int headingIndex = body.IndexOf(heading, StringComparison.Ordinal);
    Assert.True(headingIndex >= 0, $"missing section '{heading}'");
    int open = body.IndexOf("```text\n", headingIndex, StringComparison.Ordinal);
    Assert.True(open >= 0, $"missing the fenced block under '{heading}'");
    int contentStart = open + "```text\n".Length;
    int close = body.IndexOf("\n```", contentStart, StringComparison.Ordinal);
    Assert.True(close >= 0, $"unclosed fence under '{heading}'");
    return body[contentStart..close];
  }

  private static readonly (string Skill, string LegHeader, string Anchor)[] PipelineLegHeaders =
  [
      ("plan", "This is the observation leg of the scientific loop", "Before starting work, present the user with what you will do"),
      ("writing-workflows", "This is the prediction leg of the scientific loop", "Write comprehensive implementation workflows"),
      ("experiment-driven-development", "This carries the experiment and external-verdict legs", "Execute a workflow by STARTING IT"),
      ("requesting-code-review", "This is the external-verdict leg", "A review is an INDEPENDENT SESSION"),
      ("receiving-code-review", "This is the analysis leg", "Code review requires technical evaluation"),
      ("reviewing-workflows", "This is the external-verdict leg", "a verdict nobody can act on is not a verdict"),
  ];

  [Fact]
  public async Task PipelineSkills_NameTheLegBeforeTheOpeningProse()
  {
    // Grand plan: the pipeline skills name which loop leg they carry, so the
    // router's table and the carrying skill agree on the same vocabulary.
    foreach ((string skill, string legHeader, string anchor) in PipelineLegHeaders)
    {
      Result<SkillDefinition> r = await _catalog.GetAsync(skill, ct: TestContext.Current.CancellationToken);
      Assert.True(r.IsSuccess, skill);
      string body = r.Value.Body;
      int legIndex = body.IndexOf(legHeader, StringComparison.Ordinal);
      Assert.True(legIndex >= 0, $"{skill}: missing leg header '{legHeader}'");
      int anchorIndex = body.IndexOf(anchor, StringComparison.Ordinal);
      Assert.True(anchorIndex >= 0, $"{skill}: missing anchor '{anchor}'");
      Assert.True(anchorIndex > legIndex, $"{skill}: leg header must precede '{anchor}'");
    }
  }

  [Fact]
  public async Task PlanSkill_Forbids_Starting_Work_Before_The_User_Approves()
  {
    // The plan skill is the gate that keeps implementation behind the user's approval: a
    // plan presented and then acted on in the same turn is not a plan, and the gate has to
    // follow the instruction to present one or it reads as an aside.
    Result<SkillDefinition> r = await _catalog.GetAsync("plan", ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;
    Assert.Contains("Then stop.", body, StringComparison.Ordinal);
    Assert.Contains("Implementation does not begin until the user approves the plan", body, StringComparison.Ordinal);
    int presentIndex = body.IndexOf("Before starting work, present the user with what you will do", StringComparison.Ordinal);
    int gateIndex = body.IndexOf("Implementation does not begin until the user approves the plan", StringComparison.Ordinal);
    Assert.True(gateIndex > presentIndex, "the approval gate must follow the instruction to present the plan");
  }

  /// <summary>The plan skill hooks into the rest of the built-in skills: it names the loop's
  ///     router and the skills that carry the legs after the plan. A renamed or retired skill
  ///     would leave a dangling pointer, so every skill name it cites must resolve.</summary>
  [Fact]
  public async Task PlanSkill_Routes_To_The_Loop_And_Every_Skill_It_Names_Exists()
  {
    Result<IReadOnlyList<SkillDefinition>> all = await _catalog.ListAsync(TestContext.Current.CancellationToken);
    Assert.True(all.IsSuccess);
    HashSet<string> names = new(all.Value.Select(s => s.Name), StringComparer.Ordinal);

    Result<SkillDefinition> plan = await _catalog.GetAsync("plan", ct: TestContext.Current.CancellationToken);
    Assert.True(plan.IsSuccess);
    string body = plan.Value.Body;

    Assert.Contains("`scientific-method`", body, StringComparison.Ordinal);
    Assert.Contains("`writing-workflows`", body, StringComparison.Ordinal);
    Assert.Contains("`reviewing-workflows`", body, StringComparison.Ordinal);
    Assert.Contains("`experiment-driven-development`", body, StringComparison.Ordinal);
    Assert.Contains("`verification-before-completion`", body, StringComparison.Ordinal);
    Assert.Contains("`finishing-a-development-branch`", body, StringComparison.Ordinal);

    string[] cited = [.. BacktickedSkillName().Matches(body)
        .Select(m => m.Groups[1].Value)
        .Distinct(StringComparer.Ordinal)];
    Assert.NotEmpty(cited);
    Assert.All(cited, name => Assert.Contains(name, names));
  }

  [Fact]
  public async Task FinishSkill_Carries_LedgerGate_And_UntestedPredictionRuling()
  {
    // The branch-finish menu is the advisory layer's enforcement point: a branch
    // carrying an open prediction is a branch carrying an untested belief, so the
    // finish skill checks the ledger before it presents the integration menu.
    Result<SkillDefinition> r = await _catalog.GetAsync("finishing-a-development-branch", ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    string body = r.Value.Body;
    Assert.Contains("## Step 1: Verify Tests and Ledger", body, StringComparison.Ordinal);
    Assert.Contains("### The ledger gate", body, StringComparison.Ordinal);
    Assert.Contains("open prediction", body, StringComparison.Ordinal);
    Assert.Contains("record-verdict", body, StringComparison.Ordinal);
    Assert.Contains("record-skip", body, StringComparison.Ordinal);
    Assert.Contains("An untested prediction is a belief, not a result", body, StringComparison.Ordinal);
    // The slug is read from the plan's own records, never guessed: a guessed slug reads
    // a different ledger and an empty one cannot be told from an absent one.
    Assert.Contains("Confirm the slug against the workflow's own records", body, StringComparison.Ordinal);
    // Ordering, pinned positionally (the file's own precedent): a gate that drifted below
    // the continuation line would still contain every phrase above while blocking nothing.
    int gateIndex = body.IndexOf("### The ledger gate", StringComparison.Ordinal);
    int openPredictionIndex = body.IndexOf("open prediction", StringComparison.Ordinal);
    int continueIndex = body.IndexOf("Then continue to Step 2.", StringComparison.Ordinal);
    Assert.True(continueIndex >= 0, "missing the Step 2 continuation line");
    Assert.True(gateIndex < continueIndex, "the ledger gate must precede 'Then continue to Step 2.'");
    Assert.True(openPredictionIndex < continueIndex, "the open-prediction rule must precede 'Then continue to Step 2.'");
  }

  /// <summary>A shipped skill's description is the only thing a model reads before deciding to
  ///     load it, so a builtin that fails the authoring rules is a skill nothing activates. Linting
  ///     every model-activated builtin here is what makes a bad description fail the build instead
  ///     of shipping silently.
  ///     <para>MANUAL SKILLS ARE EXEMPT: the host selects them by name, so no model ever reads their
  ///     description to decide anything, and the trigger rules describe a decision that is not made.</para></summary>
  [Fact]
  public async Task EveryBuiltInSkill_HasADescriptionThatPassesTheAuthoringRules()
  {
    Result<IReadOnlyList<SkillDefinition>> r = await _catalog.ListAsync(TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess);
    Assert.All(r.Value.Where(s => !s.Manual), s =>
    {
      IReadOnlyList<SkillDescriptionFinding> findings = SkillDescriptionLinter.Lint(s.Description);
      Assert.True(findings.Count == 0,
          $"{s.Name}: " + string.Join("; ", findings.Select(f => $"{f.Rule}: {f.Message}")));
    });
  }

  /// <summary>The workspace-ui skill is the map a session reads before authoring a workspace
  ///     UI, so it names the declaration, the entry contract, the seams the UI is handed, and
  ///     the dependencies that ship with the desktop.</summary>
  [Fact]
  public async Task TheWorkspaceUiSkill_NamesTheDeclarationTheEntryAndTheSeams()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("workspace-ui",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess, r.Error?.Message);
    string body = r.Value.Body;

    Assert.Contains(".ethang/ui/Main.cs", body, StringComparison.Ordinal);
    Assert.Contains("IWorkspaceUiEntry", body, StringComparison.Ordinal);
    Assert.Contains("IWorkspaceUiContext", body, StringComparison.Ordinal);
    Assert.Contains("IGitRepositoryAccess", body, StringComparison.Ordinal);
    Assert.Contains("Lucide.Avalonia", body, StringComparison.Ordinal);
    Assert.Contains("no restart", body, StringComparison.Ordinal);
    Assert.Contains("no port", body, StringComparison.Ordinal);
    // The acting seams: a UI writes files, launches background agents and drives workflow runs
    // in the desktop's own process, so the skill names them and never calls the UI read-only.
    Assert.Contains("IFileWriteAccess", body, StringComparison.Ordinal);
    Assert.Contains("IAgentLaunchCommand", body, StringComparison.Ordinal);
    Assert.Contains("IWorkspaceUiAgentTurns", body, StringComparison.Ordinal);
    Assert.Contains("IWorkflowGraphRunner", body, StringComparison.Ordinal);
    Assert.Contains("--ui-check", body, StringComparison.Ordinal);
    Assert.DoesNotContain("not a writer", body, StringComparison.Ordinal);
    Assert.DoesNotContain("read-mostly", body, StringComparison.Ordinal);
  }

  /// <summary>The hooks skill is the map a session reads before authoring a hook.</summary>
  /// <para>It names the declaration directory, the hook points, the Hook API members,</para>
  /// <para>and the guards that keep a hook from looping forever.</para>
  [Fact]
  public async Task TheHooksSkill_NamesTheDeclarationTheHookPointsAndTheHookApi()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("hooks",
        ct: TestContext.Current.CancellationToken);
    Assert.True(r.IsSuccess, r.Error?.Message);
    string body = r.Value.Body;

    Assert.Contains(".ethang/hooks", body, StringComparison.Ordinal);
    Assert.Contains("end-turn", body, StringComparison.Ordinal);
    Assert.Contains("start-turn", body, StringComparison.Ordinal);
    Assert.Contains("turn-failed", body, StringComparison.Ordinal);
    Assert.Contains("Hook.User", body, StringComparison.Ordinal);
    Assert.Contains("Hook.System", body, StringComparison.Ordinal);
    Assert.Contains("Hook.Turn", body, StringComparison.Ordinal);
    Assert.Contains("Hook.Turn.Outcome", body, StringComparison.Ordinal);
    Assert.Contains("capped at 10", body, StringComparison.Ordinal);
    Assert.Contains("root conversation", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Get_UnknownName_Fails()
  {
    Result<SkillDefinition> r = await _catalog.GetAsync("not-a-skill", ct: TestContext.Current.CancellationToken);
    Assert.False(r.IsSuccess);
    Assert.Equal("SkillNotFound", r.Error.Code);
  }

  [Fact]
  public async Task ExecGuide_IsListed_AndViewable()
  {
    Result<IReadOnlyList<SkillDefinition>> list = await _catalog.ListAsync(TestContext.Current.CancellationToken);
    Assert.Contains(list.Value!, s => s.Name == "exec-guide");
    Result<SkillDefinition> get = await _catalog.GetAsync("exec-guide", ct: TestContext.Current.CancellationToken);
    Assert.True(get.IsSuccess);
    Assert.Contains("skill_view", get.Value.Body, StringComparison.Ordinal);
    Assert.Contains("Tools.Search(", get.Value.Body, StringComparison.Ordinal);
    // Spec-required binding (SP3): skills that say "commit work" must bind to
    // the git_commit tool — never to raw shell commits.
    Assert.Contains("git_commit", get.Value.Body, StringComparison.Ordinal);
  }
}
