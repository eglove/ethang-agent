using eThangAgent.ModelDomain;
using eThangAgent.StateDomain;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>What a workspace's own UI is handed: the workspace it belongs to and the same
///     seams the desktop's own views read through.
///     <para>THE CONTEXT IS THE WHOLE CONTRACT. A UI resolves nothing, opens no connection
///     and knows no port: everything it can reach is a member here, so what a UI may read is
///     decided once, in this file, rather than by whatever the process happens to expose.
///     </para></summary>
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

  /// <summary>The workspace's workflow definitions and their runs.</summary>
  IWorkflowStore Workflows { get; }

  /// <summary>The app's own database, read-only.</summary>
  ISelfDatabaseAccess Database { get; }

  /// <summary>The workspace's durable state keys and events.</summary>
  IStateStore State { get; }

  /// <summary>Model usage and cost.</summary>
  IUsageQueries Usage { get; }
}
