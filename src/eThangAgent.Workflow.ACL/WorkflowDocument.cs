using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace eThangAgent.Workflow.ACL;

/// <summary>One action a workflow document declares, as the document spells it.</summary>
/// <param name="Id">The action's id, or the empty string when the document gives none.</param>
/// <param name="Kind">The action's kind token, or the empty string when the document gives none.
///     </param>
/// <param name="Position">The action's 1-based position in document order.</param>
public sealed record DeclaredAction(string Id, string Kind, int Position);

/// <summary>The shape a workflow document declares: its root kind, its name, and its actions in
///     document order.
///     <para>THIS IS READ FROM THE DOCUMENT TEXT, NOT FROM THE RUNTIME'S OBJECT MODEL. The
///     framework's parse of a workflow document is lossy - it keeps the actions as untyped
///     extension data, so its typed surface reports no triggers and no actions - which means the
///     object model cannot answer what a document declares. A YAML reader can, and this is it.
///     </para>
///     <para>IT NEVER THROWS FOR A BAD DOCUMENT. A parse fault is a named failure carrying the
///     parser's own message, because the caller is a validator turning it into a report.</para>
///     </summary>
public sealed class WorkflowDocument
{
  private const string RootKind = "Workflow";

  private WorkflowDocument(string? name, IReadOnlyList<DeclaredAction> actions)
  {
    Name = name;
    Actions = actions;
  }

  /// <summary>The document's name, or null when it declares none.</summary>
  public string? Name { get; }

  /// <summary>Every action the document declares, in document order.</summary>
  public IReadOnlyList<DeclaredAction> Actions { get; }

  /// <summary>Reads a document.
  ///     <para>The root kind is checked here because it is the one fault that makes every later
  ///     question meaningless: a document whose root is not a Workflow has no actions to walk.
  ///     </para></summary>
  /// <param name="yaml">The document text.</param>
  public static WorkflowDocumentRead Read(string yaml)
  {
    YamlStream stream = [];
    try
    {
      stream.Load(new StringReader(yaml));
    }
    catch (YamlException ex)
    {
      return WorkflowDocumentRead.Malformed(ex.Message);
    }

    if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
    {
      return WorkflowDocumentRead.WrongRoot("empty");
    }

    string kind = Scalar(root, "kind");
    if (!string.Equals(kind, RootKind, StringComparison.Ordinal))
    {
      return WorkflowDocumentRead.WrongRoot(string.IsNullOrEmpty(kind) ? "(no kind)" : kind);
    }

    List<DeclaredAction> actions = [];
    if (root.Children.TryGetValue(new YamlScalarNode("actions"), out YamlNode? declared) && declared is YamlSequenceNode sequence)
    {
      foreach (YamlNode node in sequence.Children)
      {
        if (node is YamlMappingNode action)
        {
          actions.Add(new DeclaredAction(Scalar(action, "id"), Scalar(action, "kind"), actions.Count + 1));
        }
      }
    }

    return WorkflowDocumentRead.Read(new WorkflowDocument(Scalar(root, "name") is { Length: > 0 } name ? name : null, actions));
  }

  private static string Scalar(YamlMappingNode mapping, string key) =>
      mapping.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? value) && value is YamlScalarNode scalar
          ? scalar.Value ?? string.Empty
          : string.Empty;
}

/// <summary>The outcome of reading a document: the shape, or why it could not be read.
///     <para>ONE OF THE THREE IS ALWAYS SET. A document that parsed carries its shape; one that did
///     not carries the parser's message or the root kind it found instead, so a caller never has
///     to guess which happened.</para></summary>
/// <param name="Document">The shape, when the document parsed as a workflow.</param>
/// <param name="MalformedMessage">The parser's message, when the text is not YAML.</param>
/// <param name="FoundRootKind">The root kind the document declared, when it was not a Workflow.
///     </param>
public sealed record WorkflowDocumentRead(
    WorkflowDocument? Document,
    string? MalformedMessage,
    string? FoundRootKind)
{
  /// <summary>A document that parsed as a workflow.</summary>
  /// <param name="document">The shape.</param>
  public static WorkflowDocumentRead Read(WorkflowDocument document) => new(document, null, null);

  /// <summary>Text that is not YAML at all.</summary>
  /// <param name="message">The parser's own message.</param>
  public static WorkflowDocumentRead Malformed(string message) => new(null, message, null);

  /// <summary>A document whose root is not a workflow.</summary>
  /// <param name="kind">The root kind it declared.</param>
  public static WorkflowDocumentRead WrongRoot(string kind) => new(null, null, kind);

  /// <summary>True when the document parsed as a workflow.</summary>
  public bool IsWorkflow => Document is not null;
}
