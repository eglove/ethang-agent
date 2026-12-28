using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Transport.ACL;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One live agent in this window: the session's view-model, the caption it shows, and
///     where the user sees it.</summary>
/// <param name="Id">The agent's id, which is its session's root id.</param>
/// <param name="Title">The caption the agent shows: the label its launch named, else the
///     workspace directory's name, else the short id.</param>
/// <param name="ViewModel">The view-model rendering its transcript and state.</param>
/// <param name="InCell">True when the agent is shown in a cell, false when it runs in the
///     background with no card.</param>
/// <param name="Tab">The tab the agent belongs to, or null when no open tab owns its
///     workspace.</param>
internal sealed record RunningAgent(AgentId Id, string Title, AgentSessionViewModel ViewModel,
    bool InCell, AgentTabViewModel? Tab);

/// <summary>The window's list of live agents and the acts it offers on one: open it in a cell,
///     move it to the background, and stop it.
///     <para>AN AGENT IS THE SAME SESSION WHEREVER IT IS SHOWN. Opening a background agent in a
///     cell and moving a cell's agent to the background change where the user sees it and
///     nothing about the run: the same container, the same view-model, the same turn.</para>
///     <para>Must run on the UI thread.</para></summary>
internal sealed partial class MainViewModel
{
  /// <summary>Every live agent in this window: the cells that are still live, the sessions a tab
  ///     runs without a cell, and the workspace UI's background sessions.</summary>
  public IReadOnlyList<RunningAgent> RunningAgents()
  {
    List<RunningAgent> agents = [];
    foreach (AgentTabViewModel tab in Tabs)
    {
      foreach (AgentCellViewModel cell in tab.Snapshot())
      {
        if (!cell.IsFinished && (cell.RunsInOwnHost || cell.Container is not null))
        {
          agents.Add(new RunningAgent(cell.RootId, cell.Title, cell.ViewModel, InCell: true, tab));
        }
      }

      foreach (AgentTabViewModel.DetachedAgent detached in tab.DetachedAgents())
      {
        agents.Add(new RunningAgent(detached.Session.RootId,
            TitleFor(detached.Label, tab.WorkspaceRoot, detached.Session.RootId),
            detached.ViewModel, InCell: false, tab));
      }
    }

    BackgroundSession[] background;
    lock (_backgroundGate)
    {
      background = [.. _background.Values];
    }

    foreach (BackgroundSession entry in background)
    {
      if (Tabs.Any(tab => tab.FindCell(entry.Session.RootId) is not null))
      {
        continue; // already listed as a cell
      }

      agents.Add(new RunningAgent(entry.Session.RootId,
          TitleFor(entry.Label, entry.Session.WorkspaceRoot, entry.Session.RootId),
          entry.ViewModel, InCell: false, TabFor(entry.Session)));
    }

    return agents;
  }

  /// <summary>Shows one agent in a cell: an agent already shown resolves to its cell, a
  ///     background agent's session is put into a new cell of its tab, and an unknown id is
  ///     refused.</summary>
  /// <param name="agentId">The agent to show.</param>
  public Task<Result<AgentCellViewModel>> OpenAgentInCellAsync(AgentId agentId)
  {
    foreach (AgentTabViewModel tab in Tabs)
    {
      if (tab.FindCell(agentId) is { } existing)
      {
        SelectedTab = tab;
        return Task.FromResult(Result.Success(existing));
      }

      if (tab.PromoteToCell(agentId) is { } promoted)
      {
        SelectedTab = tab;
        return Task.FromResult(Result.Success(promoted));
      }
    }

    BackgroundSession? entry;
    lock (_backgroundGate)
    {
      _ = _background.TryGetValue(agentId, out entry);
    }

    if (entry is null)
    {
      return Task.FromResult(Result.Failure<AgentCellViewModel>(new DomainError("NotFound",
          $"this window runs no agent '{agentId}'.")));
    }

    if (TabFor(entry.Session) is not { } host)
    {
      return Task.FromResult(Result.Failure<AgentCellViewModel>(new DomainError("NoTab",
          $"no open tab shows the workspace of agent '{agentId}'.")));
    }


    AgentCellViewModel cell = host.AddCell(entry.Session, entry.ViewModel, entry.Label);
    lock (_backgroundGate)
    {
      _background[agentId] = entry with { Cell = cell };
    }

    SelectedTab = host;
    return Task.FromResult(Result.Success(cell));
  }

  /// <summary>Moves a cell's agent to the background: the card leaves the grid and the session
  ///     keeps running, listed as a background agent. Refused for an agent that is not shown in
  ///     a cell, and for a cell that owns no session this window can keep running.</summary>
  /// <param name="agentId">The agent whose card leaves the grid.</param>
  public Result<AgentId> MoveAgentToBackground(AgentId agentId)
  {
    foreach (AgentTabViewModel tab in Tabs)
    {
      if (tab.FindCell(agentId) is not { } cell)
      {
        continue;
      }

      BackgroundSession? entry;
      lock (_backgroundGate)
      {
        _ = _background.TryGetValue(agentId, out entry);
      }

      if (entry is { Cell: not null } && ReferenceEquals(entry.Cell, cell))
      {
        if (!tab.RemoveCellKeepingSession(cell))
        {
          return Result.Failure<AgentId>(new DomainError("NotFound",
              $"agent '{agentId}' is no longer shown in this window."));
        }

        lock (_backgroundGate)
        {
          _background[agentId] = entry with { Cell = null };
        }

        return Result.Success(agentId);
      }

      return tab.MoveCellToBackground(cell)
          ? Result.Success(agentId)
          : Result.Failure<AgentId>(new DomainError("NotRunning",
              $"agent '{agentId}' owns no session this window can keep running in the background."));
    }

    return Result.Failure<AgentId>(new DomainError("NotFound",
        $"agent '{agentId}' is not shown in a cell of this window."));
  }

  /// <summary>Force-stops one live agent by its id, wherever it is shown. Refused for an unknown
  ///     id and for an agent that is not working.</summary>
  /// <param name="agentId">The agent to stop.</param>
  public Result<AgentId> StopAgent(AgentId agentId)
  {
    if (FindRunningAgent(agentId) is not { } agent)
    {
      return Result.Failure<AgentId>(new DomainError("NotFound",
          $"this window runs no agent '{agentId}'."));
    }

    if (!agent.ViewModel.IsBusy)
    {
      return Result.Failure<AgentId>(new DomainError("NotRunning",
          $"agent {agentId} is idle; nothing to stop."));
    }

    agent.ViewModel.RequestStop();
    return Result.Success(agentId);
  }

  /// <summary>Answers a model's stop request: force-stops the agent the request names wherever
  ///     this window shows it, and answers with its id or the refusal.</summary>
  /// <param name="channel">The channel the request arrived on.</param>
  /// <param name="request">The stop request.</param>
  private void AnswerStopRequest(IRootTurnChannel channel, SessionRequestPayload request)
  {
    if (request.StopAgentId is not { Length: > 0 } raw
        || !Guid.TryParseExact(raw, "D", out Guid parsed))
    {
      Answer(channel, request, failure: new DomainError("InvalidActionInput",
          "a stop request needs a GUID agent id."));
      return;
    }

    Result<AgentId> stopped = StopAgent(new AgentId(parsed));
    if (stopped.IsSuccess)
    {
      Answer(channel, request, sessionId: stopped.Value.ToString());
    }
    else
    {
      Answer(channel, request, failure: stopped.Error);
    }
  }

  /// <summary>One live agent by its id, or null when this window runs none.</summary>
  /// <param name="agentId">The agent to find.</param>
  private RunningAgent? FindRunningAgent(AgentId agentId)
      => RunningAgents().FirstOrDefault(agent => agent.Id == agentId);

  /// <summary>The tab showing a session's workspace, or null when no open tab does.</summary>
  /// <param name="session">The session whose workspace to match.</param>
  private AgentTabViewModel? TabFor(AgentSession session)
  {
    ArgumentNullException.ThrowIfNull(session);
    return session.Services.GetService(typeof(IWorkspaceContext)) is IWorkspaceContext context
        ? Tabs.FirstOrDefault(tab => tab.OwnsWorkspace(context.WorkspaceId))
        : Tabs.FirstOrDefault(tab => string.Equals(tab.WorkspaceRoot, session.WorkspaceRoot,
            StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>The caption an agent shows: the label its launch named, else the workspace
  ///     directory's name, else the short id.</summary>
  /// <param name="label">The launch label, or null.</param>
  /// <param name="workspaceRoot">The agent's workspace directory.</param>
  /// <param name="id">The agent's id.</param>
  private static string TitleFor(string? label, string workspaceRoot, AgentId id)
  {
    if (!string.IsNullOrWhiteSpace(label))
    {
      return label;
    }

    string name = Path.GetFileName(
        workspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    return string.IsNullOrEmpty(name) ? id.ToString()[..8] : name;
  }
}
