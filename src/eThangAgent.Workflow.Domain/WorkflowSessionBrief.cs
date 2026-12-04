using System.Globalization;
using System.Text;

namespace eThangAgent.WorkflowDomain;

/// <summary>The brief a session node's launch carries: what the node asks for, which run and node
///     it belongs to, and the repeatability contract every session node runs under.
///     <para>THE NODE'S OWN INPUT IS THE WORK, VERBATIM. A node coarse enough to be one sentence
///     already carries its whole instruction, so the harness adds the facts a session cannot infer
///     - its identity, and what happens to its work if it is interrupted - and nothing else.
///     </para>
///     <para>THE REPEATABILITY CONTRACT IS STATED, NOT IMPLIED. A node interrupted by a restart
///     re-runs from scratch, so a session that assumed its earlier partial work survived would
///     resume into a state that does not exist. Saying so is what makes the node's work
///     repeatable rather than merely re-runnable.</para>
///     <para>THE RUN'S VARIABLES ARE NOT HERE. They live in the graph's checkpoint, which is the
///     runtime's own state and does not cross this seam; a brief that claimed to carry them would
///     be reporting a value it never read.</para></summary>
public static class WorkflowSessionBrief
{
  /// <summary>Renders the brief for one session node.</summary>
  /// <param name="request">What the node asks for.</param>
  /// <param name="workflowName">The workflow's catalog name.</param>
  /// <param name="runId">The run the node belongs to.</param>
  public static string Render(WorkflowSessionRequest request, string workflowName, int runId)
  {
    ArgumentNullException.ThrowIfNull(request);
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"You are node '{request.Label}' of workflow '{workflowName}', run #{runId}.");
    _ = sb.Append('\n').Append('\n').Append(request.Prompt).Append('\n');
    _ = sb.Append('\n').Append("THIS NODE IS REPEATABLE. If the run is interrupted, this node re-runs "
        + "from scratch: do not assume work from an earlier attempt survived, and leave the workspace "
        + "in a state a fresh attempt can build on.");
    if (request.PredecessorSessionId is { Length: > 0 } predecessor)
    {
      _ = sb.Append('\n').Append(CultureInfo.InvariantCulture,
          $"The previous node ran in session '{predecessor}'; its report is what this node continues from.");
    }

    return sb.ToString();
  }
}
