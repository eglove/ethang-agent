using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.StateDomain;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>What a workspace's own UI is handed: the workspace it belongs to and the same
///     seams the desktop's own views read and act through.
///     <para>THE CONTEXT IS THE WHOLE CONTRACT. A UI resolves nothing, opens no connection
///     and knows no port: everything it can reach is a member here, so what a UI may read and
///     do is decided once, in this file, rather than by whatever the process happens to expose.
///     </para>
///     <para>THE SEAMS ARE THE HARNESS'S OWN. A UI writes files through the file ACL, launches
///     agents through the launch seam, and drives workflow runs through the graph runner - the
///     same objects the desktop's views use, in the desktop's own process, with no HTTP surface
///     between them.</para>
///     <para>EVERY MEMBER ANSWERS WITH A <c>Result&lt;T&gt;</c> OR A DOMAIN RECORD: a refusal is
///     a value the UI branches on rather than an exception it catches.</para></summary>
public interface IWorkspaceUiContext
{
  /// <summary>The absolute workspace root the UI belongs to.</summary>
  string WorkspaceRoot { get; }

  /// <summary>The stable identity every durable row of this workspace keys on.</summary>
  string WorkspaceId { get; }

  /// <summary>The workspace's git repository: branch, changes, history, patches.</summary>
  IGitRepositoryAccess Git { get; }

  /// <summary>The scientific-method ledger: what this workspace has learned.</summary>
  IExperimentLedgerAccess Ledger { get; }

  /// <summary>The workspace's workflow definitions, runs and journals.</summary>
  IWorkflowStore Workflows { get; }

  /// <summary>Starts, resumes, pauses and cancels workflow runs, and streams the facts they
  ///     produce.</summary>
  IWorkflowGraphRunner WorkflowRuns { get; }

  /// <summary>The app's own database, read-only.</summary>
  ISelfDatabaseAccess Database { get; }

  /// <summary>The workspace's durable state keys and events.</summary>
  IStateStore State { get; }

  /// <summary>Model usage and cost.</summary>
  IUsageQueries Usage { get; }

  /// <summary>The workspace's files: line ranges and raw bytes.</summary>
  IFileSystemAccess Files { get; }

  /// <summary>The workspace's files: create and replace.</summary>
  IFileWriteAccess FileWrites { get; }

  /// <summary>The workspace's files: literal replacement.</summary>
  IFileEditAccess FileEdits { get; }

  /// <summary>Launches a background agent in this workspace and answers with its id.
  ///     <para>IT RETURNS AT THE LAUNCH: reading the agent's outcome is a later act, through
  ///     <see cref="AgentTurns"/> or the agent store.</para></summary>
  IAgentLaunchCommand Agents { get; }

  /// <summary>Runs one turn in a background agent and answers when it settles, with its
  ///     report.</summary>
  IWorkspaceUiAgentTurns AgentTurns { get; }

  /// <summary>Opens one of the workspace's files in the desktop's Files tab.</summary>
  IWorkspaceFileNavigation Navigation { get; }
}
