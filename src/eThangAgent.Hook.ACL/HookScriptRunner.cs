using System.Globalization;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Hook.ACL;

/// <summary>Runs workspace-authored hook scripts at a hook point.</summary>
public sealed class HookScriptRunner(IExecEngine engine, HookScriptLocator locator,
    Conversation conversation) : IHookRunner
{
  private readonly IExecEngine _engine = engine ?? throw new ArgumentNullException(nameof(engine));
  private readonly HookScriptLocator _locator = locator ?? throw new ArgumentNullException(nameof(locator));
  private readonly Conversation _conversation = conversation ?? throw new ArgumentNullException(nameof(conversation));

  /// <inheritdoc />
  public async Task<Result<HookRunOutcome>> RunAsync(HookPoint point, HookTurn turn,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(point);
    ArgumentNullException.ThrowIfNull(turn);

    Result<HookScriptListing> listing = await _locator.ListAsync(ct).ConfigureAwait(false);
    if (!listing.IsSuccess)
    {
      return Result.Failure<HookRunOutcome>(listing.Error);
    }

    List<string> notices = [];
    List<HookMessage> posted = [];

    foreach (string unknown in listing.Value.UnknownNames)
    {
      notices.Add($"unknown hook point '{unknown}' under {HookConvention.RelativeDirectory}; " +
          $"known hook points are {string.Join(", ", HookPoint.All.Select(p => p.Name))}.");
    }

    foreach (HookScript script in listing.Value.Scripts.Where(s => s.Point == point))
    {
      await RunScriptAsync(script, turn, posted, notices, ct).ConfigureAwait(false);
    }

    return Result.Success(new HookRunOutcome(posted, notices));
  }

  /// <summary>Runs one hook script and appends what it posted and any notice describing why
  ///     it could not run.</summary>
  private async Task RunScriptAsync(HookScript script, HookTurn turn, List<HookMessage> posted,
      List<string> notices, CancellationToken ct)
  {
    string stem = Path.GetFileNameWithoutExtension(script.Path);
    string scriptText;
    try
    {
      scriptText = await File.ReadAllTextAsync(script.Path, ct).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      notices.Add($"hook '{stem}' could not be read: {ex.Message}");
      return;
    }

    HookScriptGlobals? createdGlobals = null;
    IExecEngine widened = _engine is CSharpScriptExecEngine concrete
        ? concrete.WithGlobals(context =>
            {
              createdGlobals = new HookScriptGlobals(context.Registry, context.Workspace, context.Temp,
                  _conversation, turn, captureStdout: true,
                  verificationSink: context.VerificationSink,
                  execBudget: context.ExecBudget,
                  ceilings: context.Ceilings,
                  progress: context.Progress,
                  handoffTurn: context.HandoffTurn,
                  shellToken: context.ShellToken,
                  planMode: context.PlanMode);
              return createdGlobals;
            }, typeof(HookScriptGlobals))
        : _engine;

    Result<IReadOnlyList<ExecParseError>> validation = await widened
        .ValidateAsync(new ExecProgram(scriptText), ct).ConfigureAwait(false);
    if (!validation.IsSuccess)
    {
      notices.Add($"hook '{stem}' could not be validated: {validation.Error.Message}");
      return;
    }
    if (validation.Value.Count > 0)
    {
      notices.Add($"hook '{stem}' did not compile: " +
          string.Join("; ", validation.Value.Select(e =>
              string.Create(CultureInfo.InvariantCulture, $"line {e.Line}: {e.Message}"))));
      return;
    }

    ExecRunResult result = await widened.ExecuteAsync(new ExecProgram(scriptText), ct).ConfigureAwait(false);
    if (result.Status != ExecRunStatus.Completed)
    {
      string detail = result.ErrorMessage ?? string.Join("; ", result.ErrorLines);
      notices.Add($"hook '{stem}' stopped ({result.Status}): {detail}");
      return;
    }
    if (result.ErrorLines.Count > 0)
    {
      notices.Add($"hook '{stem}' failed: {string.Join("; ", result.ErrorLines)}");
      return;
    }

    if (createdGlobals is { } globals)
    {
      posted.AddRange(globals.Hook.Posted);
    }
  }
}
