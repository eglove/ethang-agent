using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using Microsoft.Agents.ObjectModel;

namespace eThangAgent.Workflow.ACL;

/// <summary>Answers whether a workflow document is runnable, without running it and without saving
///     it.
///     <para>TWO CHECKS, IN THIS ORDER. The document is read as YAML and its root kind is
///     confirmed, because a document that is not a workflow has nothing else to say; then every
///     action it declares is checked for the things the runtime does not check.</para>
///     <para>THE RUNTIME CHECKS ALMOST NOTHING. Measured: a document whose action is missing a
///     required property, whose kind does not exist, or whose ids collide builds without error and
///     fails at run time instead. Those are exactly the faults a model makes, so they are checked
///     here rather than discovered by a run.</para>
///     <para>THE KINDS ARE THE FRAMEWORK'S OWN VOCABULARY, read from
///     <see cref="BotElementKind"/>. A local allowlist would drift from the runtime and then
///     certify a document the runtime cannot build.</para>
///     <para>THE REPORT NAMES THE NODE. A document with forty actions and one fault is unreadable
///     as 'invalid yaml'; the action id and what is wrong with it are the fix.</para></summary>
public sealed class DeclarativeWorkflowYamlValidator : IWorkflowYamlValidator
{
  public Result<WorkflowValidationReport> Validate(string yaml)
  {
    if (yaml is null)
    {
      return Result.Failure<WorkflowValidationReport>(new DomainError("InvalidArgument",
          "validate needs a document; the document was null."));
    }

    if (string.IsNullOrWhiteSpace(yaml))
    {
      return Result.Success(WorkflowValidationReport.Invalid(WorkflowValidationError.Document(
          WorkflowValidationErrorKind.InvalidStructure,
          "the document is blank; a workflow needs a root of kind Workflow and at least one action.")));
    }

    WorkflowDocumentRead read = WorkflowDocument.Read(yaml);
    if (read.MalformedMessage is { } malformed)
    {
      return Result.Success(WorkflowValidationReport.Invalid(WorkflowValidationError.Document(
          WorkflowValidationErrorKind.MalformedYaml, malformed)));
    }

    if (read.FoundRootKind is { } found)
    {
      return Result.Success(WorkflowValidationReport.Invalid(WorkflowValidationError.Document(
          WorkflowValidationErrorKind.WrongRootKind,
          $"the document's root is '{found}', not a Workflow; a workflow document starts with 'kind: Workflow'.")));
    }

    WorkflowDocument document = read.Document!;
    List<WorkflowValidationError> errors = [.. Check(document.Actions)];
    return errors.Count == 0
        ? Result.Success(WorkflowValidationReport.Valid(ShapeOf(document)))
        : Result.Success(WorkflowValidationReport.Invalid(errors));
  }

  /// <summary>What is wrong with the document's actions: a missing id, an id used twice, or a kind
  ///     the runtime cannot resolve.</summary>
  private static IEnumerable<WorkflowValidationError> Check(IReadOnlyList<DeclaredAction> actions)
  {
    HashSet<string> seen = [];
    foreach (DeclaredAction action in actions)
    {
      string label = string.IsNullOrWhiteSpace(action.Id) ? $"(action {action.Position})" : action.Id;
      if (string.IsNullOrWhiteSpace(action.Id))
      {
        yield return WorkflowValidationError.Node(label, WorkflowValidationErrorKind.InvalidStructure,
            $"the {Describe(action.Kind)} action at position {action.Position} has no id; every action needs one, because the id is what a checkpoint and a node record address.");
      }
      else if (!seen.Add(action.Id))
      {
        yield return WorkflowValidationError.Node(label, WorkflowValidationErrorKind.InvalidStructure,
            $"the id '{action.Id}' is used by more than one action; ids identify nodes, so they must be unique.");
      }

      if (!IsKnownKind(action.Kind))
      {
        yield return WorkflowValidationError.Node(label, WorkflowValidationErrorKind.UnknownActionKind,
            $"the action '{label}' names the kind '{Describe(action.Kind)}', which the runtime cannot resolve.");
      }

      // AN ACTION OUTSIDE EVERY EXECUTABLE SCOPE NEVER RUNS. Measured: a document whose actions
      // sit at its root builds one executor and executes none of them, with no error at all - so
      // a document that looked complete would start a run that did nothing. The fix is the scope,
      // not the action, and the message says so.
      if (!action.InExecutableScope)
      {
        yield return WorkflowValidationError.Node(label, WorkflowValidationErrorKind.InvalidStructure,
            $"the action '{label}' sits at the document's root, which the runtime never executes; "
            + "declare it under beginDialog (kind: OnConversationStart) or under a trigger's actions.");
      }

      // AN ACTIVITY'S TEXT IS A TEMPLATE, AND ITS EXPRESSION FORM IS A BRACE. Measured: a line's
      // expression segments are the braced spans, so '{Topic.greeting}' is evaluated while
      // '=Topic.greeting' is sent verbatim as that literal text - the assignment form, applied to
      // a string, silently saying the wrong thing. The document is refused here instead.
      if (LiteralActivity(action) is { } literal)
      {
        yield return literal with { ActionId = label };
      }

      // A BARE NAME IS A PROPERTY, NOT A VARIABLE. Measured against the runtime's own path
      // parser: 'greeting' parses as a property access with no variable name at all, so the
      // executor throws 'Parameter variablePath.VariableName' when the node runs - and the run
      // still reports Completed, because the runtime reports a failed executor as an event and
      // then ends the graph. The document is refused here instead.
      if (action.VariablePath is { Length: > 0 } declared
          && PropertyPath.Create(declared) is { IsVariableReference: false })
      {
        yield return WorkflowValidationError.Node(label, WorkflowValidationErrorKind.InvalidStructure,
            $"the action '{label}' assigns to '{declared}', which names no variable: the runtime "
            + "reads a bare name as a property, so the assignment fails when the node runs. "
            + $"Name the variable's scope - 'Topic.{declared}' for a variable this dialog declares, "
            + $"or 'Global.{declared}' for one the whole workflow shares.");
      }
    }
  }

  /// <summary>The refusal an activity earns when its text is an expression written the way a
  ///     node's value is, or null when the text is a template.
  ///     <para>A LEADING '=' IS THE FORM THAT LOOKS RIGHT AND IS NOT. Measured: the runtime reads a
  ///     line's braced spans as expressions and passes everything else through verbatim, so
  ///     '=Topic.greeting' is sent as that literal text and the variable is never read.</para>
  ///     </summary>
  /// <param name="action">The action whose activity is checked.</param>
  private static WorkflowValidationError? LiteralActivity(DeclaredAction action) =>
      action.ActivityTemplate is { Length: > 0 } activity
      && activity.TrimStart().StartsWith('=', StringComparison.Ordinal)
          ? RefuseLiteral(action, activity)
          : null;

  /// <summary>The refusal itself, so the reading and the wording stay apart.</summary>
  /// <param name="action">The action whose activity is refused.</param>
  /// <param name="activity">The text it declares.</param>
  private static WorkflowValidationError RefuseLiteral(DeclaredAction action, string activity) =>
      WorkflowValidationError.Node(action.Id, WorkflowValidationErrorKind.InvalidStructure,
        $"the action '{action.Id}' sends '{activity}', which is sent verbatim: an activity is a "
        + "template, so an expression is written in braces. Write '{Topic.greeting}' to send a "
        + "variable's value, and drop the leading '=' - the runtime only reads that form as an "
        + "expression in a node's value, never in the text a node says.");

  /// <summary>The document's own shape: its name and every action it declares, in document
  ///     order.
  ///     <para>THE SHAPE TRAVELS ON THE REPORT so a caller that needs the node list - a start
  ///     refusing a document with nothing to run, a graph view, a checkpoint's node ids - reads
  ///     what validation already parsed rather than reading the YAML a second time. The document
  ///     has one reader.</para></summary>
  /// <param name="document">The document that parsed as a workflow.</param>
  private static WorkflowShape ShapeOf(WorkflowDocument document) =>
      new(document.Name, [.. document.Actions.Select(action => new WorkflowNode(
          action.Id, action.Kind, action.Position, action.AgentName, action.InExecutableScope)
      {
        ParentActionId = action.ParentActionId,
        Branch = action.Branch,
      })]);

  private static string Describe(string kind) => string.IsNullOrWhiteSpace(kind) ? "(no kind)" : kind;

  /// <summary>True when the runtime's own vocabulary names <paramref name="kind"/>.</summary>
  private static bool IsKnownKind(string kind) =>
      !string.IsNullOrWhiteSpace(kind)
      && Enum.GetNames<BotElementKind>().Contains(kind, StringComparer.Ordinal);
}
