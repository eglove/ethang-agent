using System.Globalization;
using System.Text;

namespace eThangAgent.PlanDomain;

/// <summary>What a plan step's session is told when the harness launches it: the plan, the
///     step, and the contract its completion follows.
///     <para>IT IS THE WHOLE INSTRUCTION. A launched session inherits nothing from the session
///     that wrote the plan - no transcript, no memory of the design discussion, no view of the
///     other steps - so everything it needs to do the work has to be in this text. The step's
///     own detail carries the intent; this carries the assignment and the rules around it.</para>
///     <para>IT IS RENDERED BY THE HARNESS, NOT WRITTEN BY A MODEL. The same plan step always
///     produces the same brief, and a session cannot be told a different contract than the one
///     the runner enforces.</para></summary>
public static class PlanStepBrief
{
  /// <summary>Renders the brief for one step of one plan.</summary>
  /// <param name="plan">The plan the step belongs to, as the harness read it.</param>
  /// <param name="step">The step this session works.</param>
  /// <returns>The brief, ready to become the launched session's first turn.</returns>
  public static string Render(Plan plan, PlanStep step)
  {
    ArgumentNullException.ThrowIfNull(plan);
    ArgumentNullException.ThrowIfNull(step);
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"Plan #{plan.Id}, step {step.Position} of {plan.Steps.Count}: {step.Title}\n\n");
    _ = sb.Append("THE PLAN'S GOAL\n").Append(plan.Goal.TrimEnd()).Append("\n\n");
    _ = sb.Append("WHAT THIS STEP REQUIRES\n");
    _ = sb.Append(string.IsNullOrWhiteSpace(step.Detail)
        ? "(this step carries no detail; the title above is the whole requirement)\n"
        : step.Detail.TrimEnd() + "\n");
    _ = sb.Append('\n').Append(Completion(plan, step));
    return sb.ToString();
  }

  /// <summary>The completion contract: what marking the step done means, and what happens
  ///     next.
  ///     <para>IT SAYS THE HARNESS LAUNCHES THE NEXT STEP, because that is true and a session
  ///     that believed otherwise would either stop early or try to start an agent itself. It
  ///     also says what a Done claim costs, so the verification gate is a rule the session
  ///     knows about rather than a refusal it discovers.</para></summary>
  /// <param name="plan">The plan the step belongs to.</param>
  /// <param name="step">The step this session works.</param>
  private static string Completion(Plan plan, PlanStep step)
  {
    PlanStep? next = plan.Steps
        .Where(candidate => candidate.Position > step.Position
            && candidate.Status is PlanStepStatus.Pending or PlanStepStatus.InProgress)
        .OrderBy(candidate => candidate.Position)
        .FirstOrDefault();
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"HOW THIS STEP ENDS\nMark step {step.Position} InProgress with plan.update-step when you start, and Done when the work is finished. A Done is a completion claim: it needs a command you ran that exited 0 after the newest change to the workspace, or the gate refuses it with CompletionGateNotFresh. If the step is deliberately not being done, mark it Skipped - that is the truthful exit and it is always allowed.\n");
    _ = sb.Append(next is null
        ? "This is the last step the harness has to launch: when it settles, the plan has nothing left to run.\n"
        : string.Create(CultureInfo.InvariantCulture,
            $"Completing this step is what starts step {next.Position}. The harness launches it; you do not start another agent yourself.\n"));
    return sb.ToString();
  }
}
