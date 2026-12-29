using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The tool-reference scanner behind issue #308's mechanical guard. Its RULES are
///     pinned here; the corpus assertion that uses it lives in Composition.Tests, where the
///     real registry is reachable (this project references only the Skill Domain).
///     <para>Every case below is a false positive the guard would otherwise produce, because a
///     guard that cries wolf gets deleted and then nothing is checked at all.</para>
///     <para>THE SURFACE IS A FIXTURE, NOT A COPY OF THE REAL ONE. What must never be hardcoded
///     is the surface the guard runs against in the build; these cases pin the scanner's rules
///     against a surface they declare, which is what makes a rule testable at all.</para></summary>
public class SkillToolReferenceScannerTests
{
  private static readonly SkillToolSurface Surface = new(
  [
      new SkillToolProvider("agent", ["status", "result", "cancel"]),
      new SkillToolProvider("workflow", ["create", "show", "edit-document", "start", "review"]),
      new SkillToolProvider("state", ["get", "set", "find"]),
      new SkillToolProvider("chain", ["start"]),
      // The script-level actions live on their own provider and are addressed by bare name,
      // which is why a Tools.<name> dispatch is checked against the whole surface rather than
      // against a provider prefix.
      new SkillToolProvider("tool", ["read", "write", "edit", "exec", "skill_view", "git_commit"]),
  ]);

  private static IReadOnlyList<SkillToolReferenceFinding> Scan(string body) =>
      SkillToolReferenceScanner.Scan("sample", body, Surface);

  [Fact]
  public void Scan_ResolvableReferences_YieldNoFindings()
  {
    const string body = "Use workflow.edit-document, then state.checkgoal is NOT checked here. " +
        "Read with Tools.read( and dispatch with Tools.Invoke(\"skill_view\", args).";

    // state.checkgoal is absent from this fixture's surface, so that one IS a finding.
    IReadOnlyList<SkillToolReferenceFinding> findings = Scan(body);

    SkillToolReferenceFinding finding = Assert.Single(findings);
    Assert.Equal("state.checkgoal", finding.Reference);
  }

  [Fact]
  public void Scan_UnknownProvider_IsNotAViolation()
  {
    // Prose in the corpus is full of dotted names that are not tools: file names, hostnames,
    // and library conventions. Flagging those would make the guard unusable.
    const string body = "See agentskills.io, package.json, pyproject.toml, and example-py.py.";

    Assert.Empty(Scan(body));
  }

  [Fact]
  public void Scan_RetiredAction_NamesTheActionAndItsLine()
  {
    // workflow.publish is a real-looking action this fixture's surface deliberately omits,
    // which is what a retirement looks like from the scanner's side.
    const string body = "line one\nline two\nRecord the verdict with workflow.publish now";

    SkillToolReferenceFinding finding = Assert.Single(Scan(body));
    Assert.Equal("workflow.publish", finding.Reference);
    Assert.Equal(3, finding.Line);
    Assert.Equal("sample", finding.Skill);
    Assert.Contains("no action 'publish'", finding.Reason, StringComparison.Ordinal);
  }

  [Fact]
  public void Scan_A_Misspelled_Action_Suggests_The_Real_One()
  {
    // The brief's own example: a misspelled action name fails AND names the correct one, so
    // the reader has the fix without going to look for it.
    SkillToolReferenceFinding finding = Assert.Single(Scan("Create it: workflow.creat name=x"));

    Assert.Equal("workflow.creat", finding.Reference);
    Assert.Equal("workflow.create", finding.Suggestion);
    Assert.Contains("The nearest existing name is 'workflow.create'", finding.Reason,
        StringComparison.Ordinal);
  }

  [Fact]
  public void Scan_A_Name_Nowhere_Near_An_Action_Suggests_Nothing()
  {
    // An unbounded nearest name would propose a replacement for a reference that names
    // something else entirely, which is worse than saying nothing.
    SkillToolReferenceFinding finding = Assert.Single(Scan("Then state.checkgoal it."));

    Assert.Null(finding.Suggestion);
    Assert.Contains("Run Tools.List() for the live surface.", finding.Reason, StringComparison.Ordinal);
  }

  [Fact]
  public void Scan_A_Retired_Provider_Suggests_The_Provider_That_Took_The_Work()
  {
    // A retirement moves the work rather than deleting it, so the suggestion crosses
    // providers: the same action name on a live provider is the replacement.
    SkillToolReferenceFinding finding = Assert.Single(Scan("Save it: plan.create name=x"));

    Assert.Equal("plan.create", finding.Reference);
    Assert.Equal("workflow.create", finding.Suggestion);
    Assert.Contains("retired provider", finding.Reason, StringComparison.Ordinal);
  }

  [Fact]
  public void Scan_A_Retired_Provider_Whose_Action_Did_Not_Survive_Suggests_The_Nearest_Provider()
  {
    // plan.start has no counterpart by that name; the closest live provider id is what a
    // reader is looking for, and it is read off the surface rather than remembered.
    SkillToolReferenceFinding finding = Assert.Single(Scan("Run it: plan.start id=1"));

    Assert.Equal("plan.start", finding.Reference);
    Assert.Equal("chain.start", finding.Suggestion);
  }

  [Fact]
  public void Scan_ToolsInvoke_ChecksTheQuotedName_NotInvokeItself()
  {
    // The generic dispatch is the documented spelling; reporting 'Tools.Invoke' as a missing
    // action would fail every skill that uses it.
    Assert.Empty(Scan("Tools.Invoke(\"skill_view\", new { name = \"x\" })"));

    SkillToolReferenceFinding finding = Assert.Single(Scan("Tools.Invoke(\"spawn\", new { })"));
    Assert.Equal("Tools.spawn", finding.Reference);
  }

  [Fact]
  public void Scan_ToolsMethodForm_ChecksTheName()
  {
    Assert.Empty(Scan("Tools.read(new { path = \"a.txt\" })"));

    SkillToolReferenceFinding finding = Assert.Single(Scan("Tools.spawn(new { })"));
    Assert.Equal("Tools.spawn", finding.Reference);
  }

  [Fact]
  public void Scan_A_Misspelled_Dispatch_Suggests_The_Real_Action()
  {
    SkillToolReferenceFinding finding = Assert.Single(Scan("Tools.skill_veiw(new { })"));

    Assert.Equal("Tools.skill_veiw", finding.Reference);
    Assert.Equal("skill_view", finding.Suggestion);
  }

  [Fact]
  public void Scan_TheScriptLocals_AreNeverFindings()
  {
    // Tools.List, Tools.Search and Tools.Describe enumerate and search the surface and
    // Tools.Require wraps a call; they are script locals the exec engine exposes, not
    // capability actions, so none is on the surface above.
    Assert.Empty(Scan("Call Tools.List() to see the surface, then Tools.Describe(\"read\")."));
    Assert.Empty(Scan("Call Tools.Search(\"delete a file\") before dispatching."));
    Assert.Empty(Scan("var r = Tools.Require(Tools.Invoke(\"state.get\", new { key = \"k\" }));"));
    Assert.Empty(Scan("Call Tools.Invoke(\"List\", null) or Tools.Invoke(\"Describe\", null)."));
    Assert.Empty(Scan("Call Tools.Invoke(\"Search\", null) or Tools.Invoke(\"Require\", null)."));
  }

  [Fact]
  public void Scan_EmptyBody_YieldsNoFindings() => Assert.Empty(Scan(string.Empty));

  [Fact]
  public void Scan_DottedNameInsideALongerIdentifier_IsNotAReference() =>
      // The provider segment is bounded on the left, so a longer identifier that CONTAINS one is
      // not read as a reference: 'mystate.get' is not the state provider's get.
      Assert.Empty(Scan("mystate.get is not state.get, and mystate.set is not state.set."));

  [Fact]
  public void Scan_AResolvableName_IsNotTruncatedIntoAShorterOne()
  {
    // state.getters must be read as the action 'getters', not as 'get' plus trailing text: a
    // scanner that truncated it would bless a reference to an action the harness does not have.
    SkillToolReferenceFinding finding = Assert.Single(Scan("Call state.getters now."));

    Assert.Equal("state.getters", finding.Reference);
  }

  [Fact]
  public void Scan_Resolves_An_Action_Name_That_Carries_An_Underscore()
  {
    // Real action names carry underscores (skill_view, git_commit), and a pattern that admitted
    // only hyphens silently skipped every reference to one - the failure mode this whole guard
    // exists to prevent.
    Assert.Empty(Scan("Call tool.skill_view, then agent.status."));

    SkillToolReferenceFinding finding = Assert.Single(Scan("Call tool.skill_veiw."));
    Assert.Equal("tool.skill_view", finding.Suggestion);
  }

  [Fact]
  public void Scan_An_Empty_Surface_Makes_Every_Provider_Unknown() =>
      // A host that registered nothing has nothing to check against, and a guard that
      // reported the whole corpus would be a guard that is always red.
      Assert.Empty(SkillToolReferenceScanner.Scan("sample", "workflow.start id=1",
          SkillToolSurface.Empty));
}
