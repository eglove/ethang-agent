using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>Validation builds a graph and invokes nothing.
///     <para>EVERY CASE HERE RUNS AGAINST <see cref="ValidationOnlyAgentProvider"/>, which refuses
///     any agent invocation: a document that reached an agent during validation would throw, so
///     the passing cases are themselves the proof that validation needs no model.</para></summary>
public sealed class WorkflowYamlValidatorTests
{
  private readonly DeclarativeWorkflowYamlValidator _validator = new();

  private const string TwoActions = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: SetVariable
            id: set_one
            variable: Topic.greeting
            value: hello
          - kind: SendActivity
            id: say_it
            activity: "{Topic.greeting}"
      """;

  [Fact]
  public void ValidDocument_IsValid_WithItsNodeCount()
  {
    Result<WorkflowValidationReport> report = _validator.Validate(TwoActions);

    Assert.True(report.IsSuccess, report.Error?.Message ?? "expected a report");
    Assert.True(report.Value.IsValid, string.Join("; ", report.Value.Lines));
    Assert.Equal(2, report.Value.NodeCount);
    Assert.Empty(report.Value.Errors);
  }

  /// <summary>An action at the document's root is parsed and never executed: the runtime builds one
  ///     executor and reaches only the actions inside a trigger. Measured - such a document builds
  ///     and runs nothing, with no error at all - so validation refuses it rather than certifying a
  ///     document that does nothing.</summary>
  [Fact]
  public void AnActionAtTheDocumentsRoot_IsRefused_NamingTheScope()
  {
    string yaml = """
        kind: Workflow
        name: probe
        actions:
          - kind: SetVariable
            id: orphan
            variable: Topic.greeting
            value: hello
        """;

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess);
    Assert.False(report.Value.IsValid);
    WorkflowValidationError error = Assert.Single(report.Value.Errors);
    Assert.Equal("orphan", error.ActionId);
    Assert.Contains("beginDialog", error.Message, StringComparison.Ordinal);
  }

  /// <summary>A bare variable name is refused, naming the scope the document should have used.
  ///     <para>MEASURED AGAINST THE RUNTIME'S OWN PATH PARSER: 'greeting' parses as a property
  ///     access with no variable name, so the executor throws 'Parameter variablePath.VariableName'
  ///     when the node runs - and the run then reports Completed, because the runtime reports a
  ///     failed executor as an event and ends the graph normally. A document that looks complete
  ///     would run, fail its first node, and report success.</para></summary>
  [Fact]
  public void ABareVariableName_IsRefused_NamingTheScopeToUse()
  {
    string yaml = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: SetVariable
              id: set_one
              variable: greeting
              value: hello
        """;

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess);
    Assert.False(report.Value.IsValid);
    WorkflowValidationError error = Assert.Single(report.Value.Errors);
    Assert.Equal("set_one", error.ActionId);
    Assert.Contains("Topic.greeting", error.Message, StringComparison.Ordinal);
  }

  /// <summary>Both scopes a document can name are accepted, so the refusal above is about the
  ///     missing scope rather than about the name.</summary>
  [Theory]
  [InlineData("Topic.greeting")]
  [InlineData("Global.greeting")]
  public void AScopedVariablePath_IsAccepted(string path)
  {
    string yaml = "kind: Workflow\nname: probe\nbeginDialog:\n  kind: OnConversationStart\n"
        + "  id: main\n  actions:\n    - kind: SetVariable\n      id: set_one\n"
        + "      variable: " + path + "\n      value: hello\n";

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess);
    Assert.True(report.Value.IsValid, string.Join("; ", report.Value.Lines));
  }

  /// <summary>The shape a valid report carries is the document's own: the ids, kinds, positions and
  ///     agent names a caller needs, read once by the validator and not re-parsed downstream.
  ///     </summary>
  [Fact]
  public void AValidReport_CarriesTheDocumentsShape()
  {
    Result<WorkflowValidationReport> report = _validator.Validate(TwoActions);

    Assert.True(report.IsSuccess);
    WorkflowShape shape = report.Value.Shape;
    Assert.Equal("probe", shape.Name);
    Assert.Equal(["set_one", "say_it"], [.. shape.Nodes.Select(node => node.ActionId)]);
    Assert.Equal([1, 2], [.. shape.Nodes.Select(node => node.Position)]);
    Assert.All(shape.Nodes, node => Assert.True(node.Reachable));
    Assert.True(shape.HasRunnableNode);
  }

  [Fact]
  public void BlankDocument_IsRefused_NamingTheRoot()
  {
    Result<WorkflowValidationReport> report = _validator.Validate("   ");

    Assert.True(report.IsSuccess, "an invalid document is a successful call carrying a report");
    Assert.False(report.Value.IsValid);
    Assert.Contains("blank", Assert.Single(report.Value.Errors).Message, StringComparison.Ordinal);
  }

  [Fact]
  public void MalformedYaml_IsRefused()
  {
    Result<WorkflowValidationReport> report = _validator.Validate("kind: Workflow\n  bad: [unclosed");

    Assert.True(report.IsSuccess);
    Assert.False(report.Value.IsValid);
    Assert.NotEmpty(report.Value.Errors);
  }

  /// <summary>A root of the wrong kind is the one document-level fault an author fixes by changing
  ///     a single line, so the report names the kind it found.</summary>
  [Fact]
  public void ARootOfTheWrongKind_IsRefused_NamingWhatItFound()
  {
    Result<WorkflowValidationReport> report = _validator.Validate("kind: Dialog\nname: nope\n");

    Assert.True(report.IsSuccess);
    Assert.False(report.Value.IsValid);
    WorkflowValidationError error = Assert.Single(report.Value.Errors);
    Assert.Equal(WorkflowValidationErrorKind.WrongRootKind, error.Kind);
    Assert.Contains("Dialog", error.Message, StringComparison.Ordinal);
  }

  /// <summary>The kind vocabulary is the runtime's own: SendMessage is not an action the
  ///     runtime has, and SendActivity is.</summary>
  [Fact]
  public void AnUnknownActionKind_IsRefused_NamingTheActionAndTheKind()
  {
    string yaml = """
        kind: Workflow
        name: probe
        actions:
          - kind: NotAThing
            id: whatever
        """;

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess);
    Assert.False(report.Value.IsValid);
    Assert.Contains("NotAThing", string.Join(" ", report.Value.Lines), StringComparison.Ordinal);
  }

  [Fact]
  public void ANullDocument_FailsTheCall()
  {
    Result<WorkflowValidationReport> report = _validator.Validate(null!);

    Assert.False(report.IsSuccess);
    Assert.Equal("InvalidArgument", report.Error.Code);
  }

  /// <summary>The shape carries WHICH BRANCH each node sits in, because document order alone
  ///     cannot say: two arms of one condition group are alternatives, and a graph view that
  ///     drew them as a sequence would show a path the runtime never takes.
  ///     <para>THE ELSE LIST IS ITS OWN BRANCH, so an author's alternative is distinguishable
  ///     from the group's own body.</para></summary>
  [Fact]
  public void TheShape_CarriesEachNodesBranch_AndTheEnclosingAction()
  {
    string yaml = """
        kind: Workflow
        name: branching
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: ConditionGroup
              id: choose
              conditions:
                - condition: =x = 1
                  id: yes
                  actions:
                    - kind: SendActivity
                      id: taken
                      activity: yes
                - condition: =x = 2
                  id: no
                  actions:
                    - kind: SendActivity
                      id: untaken
                      activity: no
              elseActions:
                - kind: SendActivity
                  id: otherwise
                  activity: else
        """;

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess, report.Error?.Message ?? "expected a report");
    Assert.True(report.Value.IsValid, string.Join("; ", report.Value.Lines));
    WorkflowShape shape = report.Value.Shape;
    Assert.Equal(["choose", "otherwise", "taken", "untaken"],
        [.. shape.Nodes.Select(node => node.ActionId)]);
    WorkflowNode choose = shape.Nodes[0];
    Assert.False(choose.IsInBranch);
    WorkflowNode otherwise = shape.Nodes[1];
    Assert.Equal("choose", otherwise.ParentActionId);
    Assert.Equal("else", otherwise.Branch);
    Assert.Equal("yes", shape.Nodes[2].Branch);
    Assert.Equal("no", shape.Nodes[3].Branch);
    Assert.All(shape.Nodes.Skip(1), node => Assert.Equal("choose", node.ParentActionId));
  }

  /// <summary>An activity written the way a node's value is written is refused, because the
  ///     runtime sends it verbatim.
  ///     <para>MEASURED: '=Topic.greeting' reaches the graph as that literal text and the variable
  ///     is never read, so a document that looks like it sends a value sends eleven characters
  ///     instead. Nothing about the run reports a fault - the node succeeds - which is why the
  ///     refusal has to happen before the document is saved.</para></summary>
  [Fact]
  public void AnActivityWrittenAsAnAssignment_IsRefused_NamingTheBraceForm()
  {
    const string yaml = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: SendActivity
              id: say_it
              activity: =Topic.greeting
        """;

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess, report.Error?.Message ?? "expected a report");
    Assert.False(report.Value.IsValid, "an assignment form is not an activity template");
    string line = Assert.Single(report.Value.Lines);
    Assert.Contains("say_it", line, StringComparison.Ordinal);
    Assert.Contains("{Topic.greeting}", line, StringComparison.Ordinal);
  }

  /// <summary>The brace form is the one the runtime evaluates, so it is accepted.</summary>
  [Fact]
  public void AnActivityWrittenAsABraceTemplate_IsAccepted()
  {
    const string yaml = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: SendActivity
              id: say_it
              activity: "{Topic.greeting}"
        """;

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);

    Assert.True(report.IsSuccess, report.Error?.Message ?? "expected a report");
    Assert.True(report.Value.IsValid, string.Join("; ", report.Value.Lines));
  }
}
