using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.ModelDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Which of the workspace's model choices a pick applies to.</summary>
internal enum WorkspaceModelTarget
{
  SubAgent,
  Narration,
}

/// <summary>One row of the workspace's model choices: the choice it names, the model it holds,
///     and the caption the row renders.</summary>
/// <param name="Target">The choice this row edits.</param>
/// <param name="Label">The row's caption.</param>
/// <param name="Caption">The model the row holds, or what its absence means.</param>
internal sealed record WorkspaceModelRow(WorkspaceModelTarget Target, string Label, string Caption);

/// <summary>The two model choices a workspace keeps beside its main model: the model a
///     model-launched sibling runs on, and the model the change narration is asked through.
///     Null on either member is that choice unset.</summary>
/// <param name="SubAgentModel">The model a model-launched sibling runs on.</param>
/// <param name="NarrationModel">The model the change narration is asked through.</param>
internal sealed record WorkspaceModelChoices(
    ModelSelectionEntry? SubAgentModel = null,
    ModelSelectionEntry? NarrationModel = null);

/// <summary>View-model behind the workspace's two model rows on the Models page: each row
///     names its choice and the model it holds, and each is picked from the model search the
///     window opens for that row - so the dialog always says which choice it is for.</summary>
internal sealed class ModelChoicesViewModel
{
  /// <summary>Raised when the user asks to choose a model for one row. The view opens the
  ///     search dialog and feeds the picked model back in.</summary>
  public event EventHandler<WorkspaceModelTarget>? ModelPickRequested;

  /// <summary>The two rows, in display order.</summary>
  public ObservableCollection<WorkspaceModelRow> Models { get; } = [];

  /// <summary>Opens the search dialog for the row named by the argument.</summary>
  public IRelayCommand<WorkspaceModelTarget> ChooseCommand { get; }

  /// <summary>Clears the row named by the argument back to its unset meaning.</summary>
  public IRelayCommand<WorkspaceModelTarget> ClearCommand { get; }

  /// <summary>The choices the rows currently hold.</summary>
  public WorkspaceModelChoices Choices { get; private set; }

  public ModelChoicesViewModel(WorkspaceModelChoices? choices = null)
  {
    Choices = choices ?? new WorkspaceModelChoices();
    ChooseCommand = new RelayCommand<WorkspaceModelTarget>(
        target => ModelPickRequested?.Invoke(this, target));
    ClearCommand = new RelayCommand<WorkspaceModelTarget>(Clear);
    RenderRows();
  }

  /// <summary>Feeds a picked model back in. A cancelled pick (null) changes nothing.</summary>
  /// <param name="target">The row the pick was for.</param>
  /// <param name="entry">The picked model and its vendor, or null when the pick was cancelled.</param>
  public void SetPickedModel(WorkspaceModelTarget target, ModelSelectionEntry? entry)
  {
    if (entry is null)
    {
      return;
    }

    Choices = target switch
    {
      WorkspaceModelTarget.SubAgent => Choices with { SubAgentModel = entry },
      WorkspaceModelTarget.Narration => Choices with { NarrationModel = entry },
      _ => throw new InvalidOperationException("Every workspace model target must state its own choice."),
    };
    RenderRows();
  }

  /// <summary>Clears one choice, returning its row to the unset meaning.</summary>
  private void Clear(WorkspaceModelTarget target)
  {
    Choices = target switch
    {
      WorkspaceModelTarget.SubAgent => Choices with { SubAgentModel = null },
      WorkspaceModelTarget.Narration => Choices with { NarrationModel = null },
      _ => throw new InvalidOperationException("Every workspace model target must state its own choice."),
    };
    RenderRows();
  }

  /// <summary>Rebuilds the two rows from the choices the page holds.</summary>
  private void RenderRows()
  {
    Models.Clear();
    Models.Add(new WorkspaceModelRow(WorkspaceModelTarget.SubAgent, "Default Sub-Agent",
        Caption(Choices.SubAgentModel, "the workspace's main model")));
    Models.Add(new WorkspaceModelRow(WorkspaceModelTarget.Narration, "Narration model",
        Caption(Choices.NarrationModel, "the session's own model")));
  }

  /// <summary>What one row shows: the model and its vendor, or what its absence means.</summary>
  private static string Caption(ModelSelectionEntry? entry, string unset)
      => entry switch
      {
        { Vendor: { } vendor } => $"{entry.ModelId} ({vendor})",
        { } chosen => chosen.ModelId,
        null => "(none: " + unset + ")",
      };
}
