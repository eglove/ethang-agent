using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>What a container has installed as the performer of its workflow work: the graph
///     runner, the session launcher, and the completion gate the launcher's sessions are judged
///     by.</summary>
///     <para>ONE INSTALL, THREE SEAMS, because they are one decision. A container that advances a
///     graph must be able to launch a session for its nodes and to ask whether a settled session
///     backed its work; installing them separately would let a container advance a graph it
///     cannot launch a session for, or count a node done it cannot judge.</para>
/// <param name="Runner">The runner that performs graph commands.</param>
/// <param name="Sessions">The launcher that opens a session for a node.</param>
/// <param name="Gate">The gate a settled session is judged by, or null when the host wiring
///     judges none.</param>
/// <remarks>The three seams are installed together because they are one decision.</remarks>
public sealed record WorkflowOwner(IWorkflowGraphRunner Runner, IWorkflowSessionRunner Sessions,
    IWorkflowCompletionGate? Gate);

/// <summary>The owner a container has, or none.
///     <para>THE RUN BELONGS TO WHOEVER CAN OPEN AND OBSERVE A CELL. A conversation host runs a
///     turn but owns no cell, so a workflow command it receives is HANDED OVER: the fact is
///     published and the app - which owns the cell - performs it. The app installs its owner
///     here, and the same container then performs its own commands.</para>
///     <para>READ AT CALL TIME, NEVER CAPTURED. The container is built before any tab exists, so
///     a value captured at construction would be the null it had then.</para></summary>
public sealed class WorkflowOwnerCarrier
{
  private readonly Lock _gate = new();
  private WorkflowOwner? _owner;
  private IWorkflowGraphRunner? _delegator;

  /// <summary>The installed owner, or null when this container hands commands over.</summary>
  public WorkflowOwner? Owner
  {
    get
    {
      lock (_gate)
      {
        return _owner;
      }
    }
  }

  /// <summary>Declares the runner that delegates to whichever owner is installed, so that
  ///     installing it back as the owner is refused rather than recursing.</summary>
  /// <param name="delegator">The delegating runner.</param>
  public void DeclareDelegator(IWorkflowGraphRunner delegator)
  {
    ArgumentNullException.ThrowIfNull(delegator);
    lock (_gate)
    {
      _delegator = delegator;
    }
  }

  /// <summary>Installs <paramref name="owner"/> as this container's workflow owner.</summary>
  /// <param name="owner">The runner, launcher and gate that perform workflow work.</param>
  /// <exception cref="InvalidOperationException">The owner's runner is the delegating runner
  ///     itself, so every command it received would be handed straight back to it.</exception>
  public void Install(WorkflowOwner owner)
  {
    ArgumentNullException.ThrowIfNull(owner);
    lock (_gate)
    {
      if (ReferenceEquals(owner.Runner, _delegator))
      {
        throw new InvalidOperationException(
            "the runner being installed as the workflow owner is the delegating runner, which "
            + "resolves the owner's runner: every command would be handed back to itself until "
            + "the stack is exhausted. Install the runner that performs the work.");
      }

      _owner = owner;
    }
  }

  /// <summary>Removes the installed owner, if it is still this one.</summary>
  /// <param name="runner">The runner of the owner being removed.</param>
  public void Remove(IWorkflowGraphRunner runner)
  {
    ArgumentNullException.ThrowIfNull(runner);
    lock (_gate)
    {
      if (ReferenceEquals(_owner?.Runner, runner))
      {
        _owner = null;
      }
    }
  }
}
