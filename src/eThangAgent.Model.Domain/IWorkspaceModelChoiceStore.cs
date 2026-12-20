using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain;

/// <summary>The per-(provider, workspace) stored model choice every surface resolves its
///     default from: the agent chat's pickers write it, and the desktop, a workspace UI's
///     background turn, a workflow node's session, and the HTTP API read it.
///     <para>THE KEY IS THE PAIR: the same directory may be open under more than one provider
///     and their lineups differ, so a choice is scoped to (provider, workspace).</para>
///     <para>A READ THAT FINDS NOTHING ANSWERS NULL, NEVER AN INVENTED DEFAULT: a workspace
///     that has never committed a choice has none, and the caller decides what that means for
///     its surface.</para></summary>
public interface IWorkspaceModelChoiceStore
{
  /// <summary>Reads the stored choice for one (provider, workspace) pair, or null when none
  ///     is stored.</summary>
  /// <param name="providerName">The provider the choice is scoped by.</param>
  /// <param name="workspaceRoot">The workspace the choice is scoped by.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<ModelChoice?>> ReadAsync(string providerName, string workspaceRoot,
      CancellationToken ct = default);

  /// <summary>Reads the stored sampling knob texts as the settings window saved them, or null
  ///     when none are stored. The settings window prefills its fields from this map, so the
  ///     exact text a user typed round-trips.</summary>
  /// <param name="providerName">The provider the choice is scoped by.</param>
  /// <param name="workspaceRoot">The workspace the choice is scoped by.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<IReadOnlyDictionary<string, string>?>> ReadKnobTextsAsync(string providerName,
      string workspaceRoot, CancellationToken ct = default);

  /// <summary>Stores the complete choice for one (provider, workspace) pair. A member the
  ///     choice leaves null is cleared; a value already stored unchanged is not rewritten.
  ///     A choice that fails validation writes nothing and answers the refusal.</summary>
  /// <param name="providerName">The provider the choice is scoped by.</param>
  /// <param name="workspaceRoot">The workspace the choice is scoped by.</param>
  /// <param name="choice">The complete choice to store.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> WriteAsync(string providerName, string workspaceRoot, ModelChoice choice,
      CancellationToken ct = default);
}
