using eThangAgent.ModelDomain;

namespace eThangAgent.Composition;

/// <summary>Per-container holder for the workspace's narration model. The factory fills it
///     after its preference read and before orphan repair; the remote-host supervisor
///     registration overlays the value onto the settings it serializes, so the host process
///     asks the same model the app-side session does.</summary>
public sealed class WorkspaceModelCarrier
{
  public ModelSelectionEntry? Narration { get; private set; }

  public void Fill(ModelSelectionEntry? narration) => Narration = narration;
}
