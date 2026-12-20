using System.Collections.Concurrent;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.Windows.ACL;

namespace eThangAgent.Api;

/// <summary>One open session the API is serving, and the turn gate that keeps its conversation
///     single-threaded.</summary>
internal sealed class ApiSession(AgentSession session, string workspaceRoot)
{
  /// <summary>The composed session: the same object the desktop would hold for this tab.
  ///     </summary>
  internal AgentSession Session { get; } = session;

  /// <summary>The normalized workspace root this session belongs to.</summary>
  internal string WorkspaceRoot { get; } = workspaceRoot;

  /// <summary>The session's id, as every endpoint addresses it.</summary>
  internal Guid Id => Session.RootId.Value;

  /// <summary>Held for the duration of one turn. A conversation is not safe for two turns at
  ///     once - each appends to the same message list and walks the same model - so the gate
  ///     turns concurrent requests into a refusal rather than a corrupted transcript.
  ///     </summary>
  internal SemaphoreSlim TurnGate { get; } = new(1, 1);

  /// <summary>The id of the turn currently running, or null when none is. Interrupting a turn
  ///     needs its id: the host keys its live-turn registry on it, so an interrupt without one
  ///     has nothing to stop.</summary>
  internal string? LiveTurnId { get; set; }

  /// <summary>Completes the session's row and disposes its container, which is what kills the
  ///     conversation host this session launched. Idempotent through the container's own
  ///     disposal, so a second close is an ordinary no-op.</summary>
  internal async Task CloseAsync(Action<string>? report)
  {
    await Session.Lifecycle.CompleteAsync(Session.RootId, message => report?.Invoke(message))
        .ConfigureAwait(false);
    _ = await Session.TryDisposeContainerAsync().ConfigureAwait(false);
    TurnGate.Dispose();
  }
}

/// <summary>The sessions this server has open, and the workspace claims behind them.
///     <para>ONE WORKSPACE, ONE PROCESS. A session claims its workspace through the same
///     named gate the desktop uses, so the API and the desktop can never both drive one
///     folder's history. The claim is REFCOUNTED per root: two API sessions in one workspace
///     share one claim, and the claim is released when the last of them closes.</para></summary>
internal sealed class ApiSessionRegistry(AgentSessionFactory factory, string preferredProviderId,
    IWorkspaceModelChoiceStore choices, Action<string>? report = null) : IAsyncDisposable
{
  private readonly AgentSessionFactory _factory = factory;
  private readonly string _preferredProviderId = preferredProviderId;
  private readonly IWorkspaceModelChoiceStore _choices = choices
      ?? throw new ArgumentNullException(nameof(choices));
  private readonly Action<string>? _report = report;
  private readonly ConcurrentDictionary<Guid, ApiSession> _sessions = new();
  // Named decision (IDE0028): the comparer is load-bearing and a collection expression cannot
  // carry one. WorkspaceIdentity.Normalize trims separators but does NOT change case, so two
  // spellings of one Windows directory reach here as two keys - and a case-sensitive map would
  // then mint a SECOND claim on a workspace this process already holds, which the gate refuses,
  // reporting the server's own claim as another process's.
#pragma warning disable IDE0028 // Collection initialization can be simplified
  private readonly Dictionary<string, WorkspaceLease> _leases = new(StringComparer.OrdinalIgnoreCase);
#pragma warning restore IDE0028 // Collection initialization can be simplified
  private readonly Lock _leaseGate = new();
  private bool _disposed;

  /// <summary>Every session currently open, for the list endpoint.</summary>
  internal IEnumerable<ApiSession> Open => _sessions.Values;

  /// <summary>Opens one session in <paramref name="workspaceRoot"/> on the resolved model
  ///     choice: the workspace's stored choice with the caller's named choice applied over it,
  ///     so a caller that names nothing inherits the workspace's choice in full and one that
  ///     names only some members overrides those and keeps the rest.
  ///     <para>A MODEL IS REQUIRED. The turn resolver refuses to substitute one, so a
  ///     session opened without a model would fail every turn with <c>NoModelSelected</c>;
  ///     failing here names the missing argument instead.</para></summary>
  /// <param name="workspaceRoot">The absolute workspace directory.</param>
  /// <param name="choice">The caller's model choice, or null to inherit the workspace's
  ///     stored choice in full.</param>
  /// <param name="provider">The provider to compose the session on, or null for the default.
  ///     </param>
  /// <param name="ct">Cancellation.</param>
  internal async Task<Result<ApiSession>> OpenAsync(string workspaceRoot, ModelChoice? choice,
      string? provider, CancellationToken ct)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    if (ValidateWorkspace(workspaceRoot, out string normalized) is { } invalid)
    {
      return Result.Failure<ApiSession>(invalid);
    }

    string providerName = string.IsNullOrWhiteSpace(provider) ? _preferredProviderId : provider;
    if (!Providers.IsKnown(providerName))
    {
      return Result.Failure<ApiSession>(new DomainError("UnknownProvider",
          $"'{providerName}' is not a provider this build knows."));
    }

    Result<ModelChoice> resolved = await ResolveChoiceAsync(providerName, normalized, choice, ct)
        .ConfigureAwait(false);
    return resolved.IsSuccess
        ? await OpenClaimedAsync(normalized, providerName, resolved.Value, ct).ConfigureAwait(false)
        : Result.Failure<ApiSession>(resolved.Error);
  }

  /// <summary>The refusal a workspace root earns before anything is claimed, or null when it
  ///     names an existing directory; <paramref name="normalized"/> is the normalized root.
  ///     </summary>
  private static DomainError? ValidateWorkspace(string workspaceRoot, out string normalized)
  {
    normalized = string.Empty;
    if (string.IsNullOrWhiteSpace(workspaceRoot) || !Path.IsPathFullyQualified(workspaceRoot))
    {
      return new DomainError("InvalidWorkspace",
          "'workspace' must be an absolute directory path; a relative path would resolve against "
          + "the server's own working directory rather than the caller's.");
    }

    normalized = WorkspaceIdentity.Normalize(workspaceRoot);
    return Directory.Exists(normalized)
        ? null
        : new DomainError("WorkspaceNotFound",
            $"the workspace '{normalized}' is not a directory.");
  }

  /// <summary>The choice the session runs under: the caller's choice applied over the
  ///     workspace's stored choice, refused when neither names a model.</summary>
  private async Task<Result<ModelChoice>> ResolveChoiceAsync(string providerName,
      string normalized, ModelChoice? choice, CancellationToken ct)
  {
    Result<ModelChoice?> stored = await _choices.ReadAsync(providerName, normalized, ct)
        .ConfigureAwait(false);
    if (!stored.IsSuccess)
    {
      return Result.Failure<ModelChoice>(stored.Error);
    }

    ModelChoice? resolved = choice?.Over(stored.Value) ?? stored.Value;
    return resolved is { NamesAModel: true }
        ? Result.Success(resolved)
        : Result.Failure<ModelChoice>(new DomainError("MissingModel",
            "'choice' names no model and this workspace has no stored choice: the harness never "
            + "substitutes a model, so a session opened without one would refuse every turn. "
            + "Read GET /v1/models for the ids."));
  }

  /// <summary>Claims the workspace, builds the session, applies the resolved choice to its
  ///     live preferences, and registers it.</summary>
  private async Task<Result<ApiSession>> OpenClaimedAsync(string normalized, string providerName,
      ModelChoice choice, CancellationToken ct)
  {
    Result<bool> claimed = Claim(normalized);
    if (!claimed.IsSuccess)
    {
      return Result.Failure<ApiSession>(claimed.Error);
    }

    Result<AgentSession> created = await _factory
        .CreateAsync(normalized, providerName, conversationSeed: null, ct)
        .ConfigureAwait(false);
    if (!created.IsSuccess)
    {
      Release(normalized);
      return Result.Failure<ApiSession>(created.Error);
    }

    AgentSession session = created.Value;
    if (session.Preferences is { } preferences)
    {
      choice.ApplyTo(preferences);
    }

    ApiSession opened = new(session, normalized);
    _sessions[opened.Id] = opened;
    return Result.Success(opened);
  }


  /// <summary>The session with this id, or null when none is open.</summary>
  internal ApiSession? Find(Guid id) => _sessions.TryGetValue(id, out ApiSession? session)
      ? session
      : null;

  /// <summary>Closes one session: completes its row, disposes its container (which kills its
  ///     host), and releases this server's claim on the workspace when it was the last one.
  ///     False when no session with that id is open.</summary>
  /// <param name="id">The session to close.</param>
  internal async Task<bool> CloseAsync(Guid id)
  {
    if (!_sessions.TryRemove(id, out ApiSession? session))
    {
      return false;
    }

    await session.CloseAsync(_report).ConfigureAwait(false);
    Release(session.WorkspaceRoot);
    return true;
  }

  /// <summary>Closes every session and releases every workspace claim.</summary>
  public async ValueTask DisposeAsync()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    foreach (Guid id in _sessions.Keys.ToArray())
    {
      _ = await CloseAsync(id).ConfigureAwait(false);
    }

    lock (_leaseGate)
    {
      foreach (WorkspaceLease lease in _leases.Values)
      {
        lease.ForceRelease();
      }

      _leases.Clear();
    }
  }

  /// <summary>Takes or retains this server's claim on a workspace.</summary>
  private Result<bool> Claim(string normalizedRoot)
  {
    lock (_leaseGate)
    {
      if (_leases.TryGetValue(normalizedRoot, out WorkspaceLease? existing))
      {
        existing.Retain();
        return Result.Success(true);
      }

      SingleInstanceGate? gate = SingleInstanceGate.TryAcquire(
          SingleInstanceGate.NameFor(normalizedRoot));
      if (gate is null)
      {
        return Result.Failure<bool>(new DomainError("WorkspaceLocked",
            $"the workspace '{normalizedRoot}' is open in another process; a workspace is driven "
            + "by one process at a time so two of them can never write its history."));
      }

      _leases[normalizedRoot] = new WorkspaceLease(gate);
      return Result.Success(true);
    }
  }

  /// <summary>Drops one claim, releasing the workspace when it was the last.</summary>
  private void Release(string normalizedRoot)
  {
    lock (_leaseGate)
    {
      if (!_leases.TryGetValue(normalizedRoot, out WorkspaceLease? lease))
      {
        return;
      }

      if (lease.Release())
      {
        _ = _leases.Remove(normalizedRoot);
      }
    }
  }

  /// <summary>One workspace's claim, held until the last session on it closes.</summary>
  private sealed class WorkspaceLease(SingleInstanceGate gate)
  {
    private readonly SingleInstanceGate _gate = gate;
    private int _holders = 1;

    /// <summary>Takes one more hold on the claim.</summary>
    internal void Retain() => _holders++;

    /// <summary>Releases the claim whatever the hold count says. Used only by the registry's
    ///     own teardown, where the count no longer matters.</summary>
    internal void ForceRelease() => _gate.Dispose();

    /// <summary>Drops one hold; true when that was the last, which releases the claim.
    ///     </summary>
    internal bool Release()
    {
      _holders--;
      if (_holders > 0)
      {
        return false;
      }

      _gate.Dispose();
      return true;
    }
  }
}
