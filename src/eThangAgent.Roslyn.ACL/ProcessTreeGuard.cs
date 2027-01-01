using System.Diagnostics;

namespace eThangAgent.Roslyn.ACL;

/// <summary>What a guard observed over one run's lifetime.</summary>
public sealed record ProcessTreeGuardOutcome(bool ProcessCountExceeded, int PeakProcesses);

/// <summary>Samples a spawned process TREE against its process-count ceiling (spec D10)
///     and kills it outright on breach: a runaway fan-out is stopped, and the model
///     reads a named ceiling instead of a half-alive program. The kill is the
///     contract. Additive to containment, never a replacement: the caller's
///     kill-on-close Job Object still owns the tree's lifetime.<para>Memory is
///     deliberately NOT policed (issue #258): a spawned tree is an external process
///     the harness does not own, so a legitimate build or test run must never be
///     killed for growing. The guard counts processes and nothing else.</para></summary>
internal sealed class ProcessTreeGuard : IDisposable
{
  private readonly Process _root;
  private readonly int _processCeiling;
  private readonly Timer _timer;
  private readonly int _rootId;
  private readonly DateTime _rootStartedAt;
  private int _peakProcesses;
  private int _sampling;
  private int _breached;

  public ProcessTreeGuard(Process root, int processCeiling, TimeSpan sampleInterval)
  {
    ArgumentNullException.ThrowIfNull(root);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processCeiling);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleInterval.Ticks);

    _root = root;
    _rootId = root.Id;
    _rootStartedAt = RootStartTime(root);
    _processCeiling = processCeiling;
    _timer = new Timer(static state => ((ProcessTreeGuard)state!).Sample(), this, sampleInterval, sampleInterval);
  }

  /// <summary>The latest observation. A breach is TERMINAL and its flags are sticky:
  ///     the run was killed for that reason, so no later tick can erase it. This is
  ///     load-bearing, not cosmetic — the timer is periodic and keeps firing after the
  ///     kill, so without the latch a post-kill sample of the (now empty) tree would
  ///     overwrite the breach with a clean outcome and the caller would report a bare
  ///     non-zero exit with no ceiling error at all.</summary>
  public ProcessTreeGuardOutcome Outcome { get; private set; } = new(false, 0);

  private void Sample()
  {
    // Terminal latch: once a breach has been observed the guard stops sampling for
    // good, so the reason the tree died can never be cleared by a later tick. The
    // re-entrancy check keeps a sample that outruns the interval from stacking.
    if (Volatile.Read(ref _breached) == 1 || Interlocked.Exchange(ref _sampling, 1) == 1)
    {
      return;
    }

    try
    {
      int count = CountTree();
      _peakProcesses = Math.Max(_peakProcesses, count);

      if (count > _processCeiling)
      {
        Outcome = new ProcessTreeGuardOutcome(true, _peakProcesses);
        // Published BEFORE the kill so no tick can observe a breached tree without
        // the latch set.
        Volatile.Write(ref _breached, 1);
        KillTree();
        return;
      }

      Outcome = new ProcessTreeGuardOutcome(false, _peakProcesses);
    }
    // Named decision (CA1031): sampling must never fault the run it is guarding.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      // A failed sample is a missed sample; the next tick retries.
    }
    finally
    {
      _ = Interlocked.Exchange(ref _sampling, 0);
    }
  }

  /// <summary>The guarded process's start time; DateTime.MinValue when it cannot be read,
  ///     which turns the parent-presence check off rather than rejecting real children.</summary>
  private static DateTime RootStartTime(Process root)
  {
    try
    {
      return root.StartTime;
    }
    catch (Exception ex) when (ex is InvalidOperationException
        or System.ComponentModel.Win32Exception or NotSupportedException)
    {
      return DateTime.MinValue;
    }
  }

  /// <summary>One live process as one sample observed it: its id, the id recorded as its
  ///     parent, and when it started.</summary>
  internal readonly record struct ProcessSample(int Id, int ParentId, DateTime StartedAt);

  /// <summary>The size of the tree rooted at the guarded process, one sample deep.</summary>
  private int CountTree()
  {
    List<ProcessSample> processes = [];
    foreach (Process candidate in Process.GetProcesses())
    {
      try
      {
        processes.Add(new ProcessSample(candidate.Id, ProcessTree.ParentOf(candidate.Id),
            candidate.StartTime));
      }
      // Named decision (CA1031): a process that exits mid-enumeration is expected.
#pragma warning disable CA1031 // Do not catch general exception types
      catch (Exception)
#pragma warning restore CA1031 // Do not catch general exception types
      {
        // Exited between enumeration and the read; it is simply not part of the tree.
      }
      finally
      {
        candidate.Dispose();
      }
    }

    return TreeMembers(processes, _rootId, _rootStartedAt).Count;
  }

  /// <summary>The root plus every sampled process whose parent chain reaches it. A recorded
  ///     parent id is only a number: once a parent exits its id can be reused by a member of
  ///     this tree, and unrelated processes still name that id as their parent. A child can
  ///     never have started before its parent, so an edge whose child predates the member it
  ///     names is stale and joins nothing. The closure is bounded by the sample's edge count,
  ///     so a pid-reuse cycle cannot loop forever.</summary>
  internal static HashSet<int> TreeMembers(
      IReadOnlyList<ProcessSample> processes, int rootId, DateTime rootStartedAt)
  {
    Dictionary<int, List<ProcessSample>> childrenOf = ChildrenByParent(processes, rootId);
    HashSet<int> members = [rootId];
    Queue<(int Id, DateTime StartedAt)> frontier = new();
    frontier.Enqueue((rootId, rootStartedAt));
    while (frontier.Count > 0)
    {
      (int id, DateTime startedAt) = frontier.Dequeue();
      if (!childrenOf.TryGetValue(id, out List<ProcessSample>? children))
      {
        continue;
      }

      // members.Add is the filter AND the bookkeeping: only a newly discovered child
      // joins the frontier, so each process is visited exactly once.
      foreach (ProcessSample child in children)
      {
        if (child.StartedAt < startedAt)
        {
          continue;
        }

        if (members.Add(child.Id))
        {
          frontier.Enqueue((child.Id, child.StartedAt));
        }
      }
    }

    return members;
  }

  /// <summary>The sampled children of each parent id; the root is never a child, and a pid
  ///     listed more than once counts once (its newest observation).</summary>
  private static Dictionary<int, List<ProcessSample>> ChildrenByParent(
      IReadOnlyList<ProcessSample> processes, int rootId)
  {
    Dictionary<int, ProcessSample> nodes = [];
    foreach (ProcessSample sample in processes)
    {
      nodes[sample.Id] = sample;
    }

    Dictionary<int, List<ProcessSample>> childrenOf = [];
    foreach (ProcessSample sample in nodes.Values)
    {
      if (sample.Id == rootId)
      {
        continue;
      }

      if (!childrenOf.TryGetValue(sample.ParentId, out List<ProcessSample>? children))
      {
        children = [];
        childrenOf[sample.ParentId] = children;
      }

      children.Add(sample);
    }

    return childrenOf;
  }

  private void KillTree()
  {
    // Named decision (CA1031): a failed kill must not crash the run — the process may
    // already have exited, or the job may have reaped it first.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      _root.Kill(entireProcessTree: true);
    }
    catch (Exception)
    {
      // Already exited.
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  public void Dispose() => _timer.Dispose();
}
