using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace eThangAgent.Workflow.ACL;

/// <summary>One action a workflow document declares, as the document spells it.</summary>
/// <param name="Id">The action's id, or the empty string when the document gives none.</param>
/// <param name="Kind">The action's kind token, or the empty string when the document gives none.
///     </param>
/// <param name="Position">The action's 1-based position in document order.</param>
/// <param name="AgentName">The agent an agent action names, or the empty string when the action
///     names none. The runtime invokes an agent by this name and never passes the action id to the
///     invocation seam, so the name is the only handle that seam carries back to the action that
///     asked for it.</param>
/// <param name="InExecutableScope">True when the action sits inside a scope the runtime builds an
///     executor for - a conversation-start trigger or a declared trigger - and false when it sits
///     at the document's root. A root-level action is parsed and then ignored: the runtime builds
///     one executor for the document and never reaches the action, so a document that declares its
///     actions there runs nothing and reports no error.</param>
public sealed record DeclaredAction(string Id, string Kind, int Position, string AgentName,
    bool InExecutableScope);

/// <summary>The shape a workflow document declares: its root kind, its name, and its actions in
///     document order.
///     <para>THIS IS READ FROM THE DOCUMENT TEXT, NOT FROM THE RUNTIME'S OBJECT MODEL. The
///     framework's parse of a workflow document is lossy - it keeps the actions as untyped
///     extension data, so its typed surface reports no triggers and no actions - which means the
///     object model cannot answer what a document declares. A YAML reader can, and this is it.
///     </para>
///     <para>EVERY SCOPE IS WALKED, NOT JUST THE ROOT. An action lives wherever its scope puts it:
///     a conversation-start trigger, a loop body, a condition branch, an else branch. A reader that
///     looked only at the document's top level would report a document of one action as empty and
///     would never find the node a checkpoint is keyed by.</para>
///     <para>IT NEVER THROWS FOR A BAD DOCUMENT. A parse fault is a named failure carrying the
///     parser's own message, because the caller is a validator turning it into a report.</para>
///     </summary>
public sealed class WorkflowDocument
{
  private const string RootKind = "Workflow";

  private static readonly string[] ActionKeys = ["actions", "elseActions"];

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
    Collect(root, actions, inExecutableScope: false);
    CollectScopes(root, actions);
    return WorkflowDocumentRead.Read(new WorkflowDocument(
        Scalar(root, "name") is { Length: > 0 } name ? name : null, actions));
  }

  /// <summary>Collects the actions the document's own scopes declare: the conversation-start
  ///     trigger, and every trigger in the trigger list. A document declares its actions inside
  ///     those scopes, so a walk that skipped them would report no nodes at all.</summary>
  private static void CollectScopes(YamlMappingNode root, List<DeclaredAction> actions)
  {
    if (root.Children.TryGetValue(new YamlScalarNode("beginDialog"), out YamlNode? begin)
        && begin is YamlMappingNode beginDialog)
    {
      Collect(beginDialog, actions, inExecutableScope: true);
    }

    if (!root.Children.TryGetValue(new YamlScalarNode("triggers"), out YamlNode? declared)
        || declared is not YamlSequenceNode triggers)
    {
      return;
    }

    foreach (YamlNode trigger in triggers.Children)
    {
      if (trigger is YamlMappingNode mapping)
      {
        Collect(mapping, actions, inExecutableScope: true);
      }
    }
  }

  /// <summary>Collects the actions a scope declares, then descends into each one, so a nested
  ///     action is reported after the action that contains it.</summary>
  /// <param name="scope">The mapping whose actions are collected.</param>
  /// <param name="actions">The list being built.</param>
  /// <param name="inExecutableScope">Whether this scope is one the runtime builds an executor for.
  ///     </param>
  private static void Collect(YamlMappingNode scope, List<DeclaredAction> actions,
      bool inExecutableScope)
  {
    foreach (string key in ActionKeys)
    {
      if (!scope.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? declared)
          || declared is not YamlSequenceNode sequence)
      {
        continue;
      }

      foreach (YamlNode node in sequence.Children)
      {
        if (node is not YamlMappingNode action)
        {
          continue;
        }

        actions.Add(new DeclaredAction(Scalar(action, "id"), Scalar(action, "kind"),
            actions.Count + 1, AgentNameOf(action), inExecutableScope));
        Collect(action, actions, inExecutableScope);
        CollectConditions(action, actions, inExecutableScope);
      }
    }
  }

  /// <summary>Collects the actions each condition branch declares. A condition group carries its
  ///     branches under 'conditions', and each branch is its own scope.</summary>
  /// <param name="action">The action whose branches are collected.</param>
  /// <param name="actions">The list being built.</param>
  /// <param name="inExecutableScope">Whether the enclosing scope is executable.</param>
  private static void CollectConditions(YamlMappingNode action, List<DeclaredAction> actions,
      bool inExecutableScope)
  {
    if (!action.Children.TryGetValue(new YamlScalarNode("conditions"), out YamlNode? declared)
        || declared is not YamlSequenceNode conditions)
    {
      return;
    }

    foreach (YamlNode node in conditions.Children)
    {
      if (node is YamlMappingNode branch)
      {
        Collect(branch, actions, inExecutableScope);
      }
    }
  }

  /// <summary>The agent name an action declares, or the empty string when it declares none.
  ///     <para>THE NAME IS NESTED UNDER 'agent', so it is read from that mapping rather than from
  ///     the action's own keys; an action that names no agent has nothing to resolve.</para>
  ///     </summary>
  private static string AgentNameOf(YamlMappingNode action) =>
      action.Children.TryGetValue(new YamlScalarNode("agent"), out YamlNode? agent)
          && agent is YamlMappingNode mapping
              ? Scalar(mapping, "name")
              : string.Empty;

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
