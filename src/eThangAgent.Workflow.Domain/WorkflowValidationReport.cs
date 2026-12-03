namespace eThangAgent.WorkflowDomain;

/// <summary>What kind of fault a validation error is, so a caller can branch on the shape of
///     the problem instead of matching message text.</summary>
public enum WorkflowValidationErrorKind
{
  /// <summary>The text is not YAML at all.</summary>
  MalformedYaml,

  /// <summary>The document's root is not a workflow.</summary>
  WrongRootKind,

  /// <summary>An action names a kind the runtime cannot resolve.</summary>
  UnknownActionKind,

  /// <summary>The document is structurally a workflow but breaks one of its rules.</summary>
  InvalidStructure,
}

/// <summary>One reason a document was refused.
///     <para>THE ACTION ID IS WHAT MAKES A REFUSAL ACTIONABLE. A document with forty nodes and
///     one bad kind is unreadable as 'invalid yaml'; naming the node and the kind it could not
///     resolve is the fix. <see cref="ActionId"/> is null when the fault belongs to the document
///     as a whole - a malformed root, a parser error.</para></summary>
/// <param name="ActionId">The node the fault belongs to, or null for a document-level fault.
///     </param>
/// <param name="Kind">What kind of fault this is.</param>
/// <param name="Message">What is wrong, and what to do about it.</param>
public sealed record WorkflowValidationError(
    string? ActionId,
    WorkflowValidationErrorKind Kind,
    string Message)
{
  /// <summary>Builds a document-level error, with no action id.</summary>
  /// <param name="kind">What kind of fault this is.</param>
  /// <param name="message">What is wrong.</param>
  public static WorkflowValidationError Document(WorkflowValidationErrorKind kind, string message) =>
      new(null, kind, message);

  /// <summary>Builds a node-level error naming the action it belongs to.</summary>
  /// <param name="actionId">The offending node's action id.</param>
  /// <param name="kind">What kind of fault this is.</param>
  /// <param name="message">What is wrong.</param>
  public static WorkflowValidationError Node(string actionId, WorkflowValidationErrorKind kind,
      string message) =>
      new(actionId, kind, message);

  /// <summary>The error as one line: the node first when there is one, then the message.</summary>
  public override string ToString() =>
      ActionId is { } id ? $"{id}: {Message}" : Message;
}

/// <summary>The outcome of validating a document: whether it is runnable, how many nodes it has,
///     and every reason it was refused, in document order.
///     <para>A REPORT IS NEVER A REFUSAL. Validation always answers with a report; the
///     <c>Result</c> around it fails only for a fault in the CALL - a null document - so a caller
///     can render 'invalid, here is why' without distinguishing it from 'the tool broke'.</para>
///     </summary>
/// <param name="IsValid">True when the document is runnable.</param>
/// <param name="Shape">The nodes the document declares, in document order; an empty shape when
///     it could not be read.</param>
/// <param name="Errors">Every reason the document was refused, in document order.</param>
public sealed record WorkflowValidationReport(
    bool IsValid,
    WorkflowShape Shape,
    IReadOnlyList<WorkflowValidationError> Errors)
{
  /// <summary>How many nodes the document declares; 0 when it could not be read.</summary>
  public int NodeCount => Shape.Nodes.Count;

  /// <summary>A valid report for a document of <paramref name="nodeCount"/> unnamed nodes.
  ///     <para>THE NODES ARE SYNTHETIC, because a count alone cannot say what a document
  ///     declares. A caller that needs the real ids, kinds and agent names validates a document
  ///     and reads <see cref="Shape"/>; this overload exists for the cases whose subject is the
  ///     count.</para></summary>
  /// <param name="nodeCount">How many nodes the document declares.</param>
  public static WorkflowValidationReport Valid(int nodeCount) =>
      Valid(new WorkflowShape(null, [.. Enumerable.Range(1, nodeCount).Select(position =>
          new WorkflowNode($"node_{position}", "Action", position, string.Empty, true))]));

  /// <summary>A valid report carrying the shape the document declares.</summary>
  /// <param name="shape">The nodes the document declares.</param>
  public static WorkflowValidationReport Valid(WorkflowShape shape)
  {
    ArgumentNullException.ThrowIfNull(shape);
    return new(true, shape, []);
  }

  /// <summary>An invalid report carrying every reason, in document order.</summary>
  /// <param name="errors">The reasons the document was refused.</param>
  public static WorkflowValidationReport Invalid(IReadOnlyList<WorkflowValidationError> errors)
  {
    ArgumentNullException.ThrowIfNull(errors);
    return new(false, WorkflowShape.Empty, errors);
  }

  /// <summary>An invalid report carrying one reason.</summary>
  /// <param name="error">The reason the document was refused.</param>
  public static WorkflowValidationReport Invalid(WorkflowValidationError error)
  {
    ArgumentNullException.ThrowIfNull(error);
    return new(false, WorkflowShape.Empty, [error]);
  }

  /// <summary>The report as one line per fault, each naming its node when it has one.</summary>
  public IReadOnlyList<string> Lines => [.. Errors.Select(error => error.ToString())];
}
