using System.Globalization;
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
    bool InExecutableScope)
{
  /// <summary>The action whose branch declares this one, or the empty string when it sits
  ///     directly in an executable scope.</summary>
  public string ParentActionId { get; init; } = string.Empty;

  /// <summary>Which branch of <see cref="ParentActionId"/> declares this action: <c>body</c>,
  ///     <c>else</c>, or the id of the condition arm. Empty when it has no enclosing action.
  ///     </summary>
  public string Branch { get; init; } = string.Empty;

  /// <summary>The activity template an activity action declares, or the empty string when it
  ///     declares none.
  ///     <para>THE TEXT IS A TEMPLATE, NOT AN EXPRESSION. Measured against the runtime: a line's
  ///     expression segments are the braced spans, so '{Topic.greeting}' is evaluated to the
  ///     variable's value while '=Topic.greeting' is sent verbatim as that literal text. The value
  ///     is carried here so the validator can refuse the form that silently sends the wrong
  ///     thing.</para></summary>
  public string ActivityTemplate { get; init; } = string.Empty;

  /// <summary>The target path a variable-assigning action declares, or the empty string when it
  ///     declares none.
  ///     <para>THE PATH IS NOT A NAME. The runtime parses it as a property path, where a bare
  ///     identifier is a property rather than a variable, so 'greeting' names no variable at all
  ///     and the action fails when it runs. The value is carried here so the validator can say so
  ///     before the document is saved.</para></summary>
  public string VariablePath { get; init; } = string.Empty;
}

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

  /// <summary>The branch name an action's own action list declares.</summary>
  private const string BodyBranch = "body";

  /// <summary>The keys that declare an action list, each with the branch name it declares.
  ///     <para>THE ELSE LIST IS A DIFFERENT BRANCH from the action's own list: a condition
  ///     group's else arm runs only when no condition held, so a reader that drew both as the
  ///     same sequence would hide the alternative the document declares.</para></summary>
  private static readonly (string Key, string Branch)[] ActionKeys =
      [("actions", BodyBranch), ("elseActions", ElseBranch)];

  /// <summary>The branch name an else list declares.</summary>
  private const string ElseBranch = "else";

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
  /// <param name="parentActionId">The action whose branch this scope is, or empty for a scope
  ///     that belongs to no action.</param>
  /// <param name="branch">The branch this scope declares: empty at the document's own scopes,
  ///     and otherwise the branch name the enclosing action gave it.</param>
  private static void Collect(YamlMappingNode scope, List<DeclaredAction> actions,
      bool inExecutableScope, string parentActionId = "", string branch = "")
  {
    foreach ((string key, string declaredBranch) in ActionKeys)
    {
      if (!scope.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? declared)
          || declared is not YamlSequenceNode sequence)
      {
        continue;
      }

      // THE ELSE LIST IS A DIFFERENT BRANCH FROM THE ACTION LIST, so a node's branch is the
      // list it is declared in whenever the scope belongs to an action. A scope that belongs to
      // no action - the document's own beginDialog or trigger - declares nodes in no branch at
      // all, because there is no alternative to distinguish them from.
      string nodeBranch = parentActionId.Length > 0 && declaredBranch == ElseBranch
          ? ElseBranch
          : branch;
      foreach (YamlNode node in sequence.Children)
      {
        if (node is not YamlMappingNode action)
        {
          continue;
        }

        string id = Scalar(action, "id");
        actions.Add(new DeclaredAction(id, Scalar(action, "kind"), actions.Count + 1,
            AgentNameOf(action), inExecutableScope)
        {
          ParentActionId = parentActionId,
          Branch = nodeBranch,
          VariablePath = Scalar(action, "variable"),
          ActivityTemplate = ActivityOf(action),
        });
        // A NODE'S OWN LISTS ARE ITS OWN BRANCHES, so its children are named by the list they
        // sit in rather than by the branch the node itself belongs to.
        Collect(action, actions, inExecutableScope, id, BodyBranch);
        CollectConditions(action, actions, inExecutableScope, id);
      }
    }
  }

  /// <summary>Collects the actions each condition branch declares. A condition group carries its
  ///     branches under 'conditions', and each branch is its own scope.</summary>
  /// <param name="action">The action whose branches are collected.</param>
  /// <param name="actions">The list being built.</param>
  /// <param name="inExecutableScope">Whether the enclosing scope is executable.</param>
  /// <param name="parentActionId">The condition group the branches belong to.</param>
  private static void CollectConditions(YamlMappingNode action, List<DeclaredAction> actions,
      bool inExecutableScope, string parentActionId)
  {
    if (!action.Children.TryGetValue(new YamlScalarNode("conditions"), out YamlNode? declared)
        || declared is not YamlSequenceNode conditions)
    {
      return;
    }

    int arm = 0;
    foreach (YamlNode node in conditions.Children)
    {
      if (node is YamlMappingNode branch)
      {
        arm++;
        // A BRANCH IS NAMED BY ITS OWN ID when it declares one, so the arm a node sits in is
        // the name the document gave it rather than a number the reader invented. An arm that
        // declares no id falls back to its ordinal, which still separates the arms.
        string name = Scalar(branch, "id") is { Length: > 0 } declaredId
            ? declaredId
            : string.Create(CultureInfo.InvariantCulture, $"arm{arm}");
        Collect(branch, actions, inExecutableScope, parentActionId, name);
      }
    }
  }

  /// <summary>The agent name an action declares, or the empty string when it declares none.
  ///     <para>THE NAME IS NESTED UNDER 'agent', so it is read from that mapping rather than from
  ///     the action's own keys; an action that names no agent has nothing to resolve.</para>
  ///     </summary>
  /// <summary>The activity text an action declares, or the empty string when it declares none.
  ///     <para>AN ACTIVITY IS EITHER A BARE STRING OR A MAPPING WITH A 'text' LIST, so both shapes
  ///     are read here: a document that spells its activity the long way declares the same text as
  ///     one that spells it on one line.</para></summary>
  private static string ActivityOf(YamlMappingNode action) =>
      !action.Children.TryGetValue(new YamlScalarNode("activity"), out YamlNode? declared)
          ? string.Empty
          : declared switch
          {
            YamlScalarNode scalar => scalar.Value ?? string.Empty,
            YamlMappingNode mapping
                when mapping.Children.TryGetValue(new YamlScalarNode("text"), out YamlNode? text) =>
                TextOf(text),
            _ => string.Empty,
          };

  /// <summary>The text a 'text' node declares, as one string.</summary>
  /// <param name="text">The declared node.</param>
  private static string TextOf(YamlNode text) => text switch
  {
    YamlScalarNode line => line.Value ?? string.Empty,
    YamlSequenceNode lines => string.Join(' ', lines.Children.OfType<YamlScalarNode>()
        .Select(line => line.Value)),
    _ => string.Empty,
  };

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
