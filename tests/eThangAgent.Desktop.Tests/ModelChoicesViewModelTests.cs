using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The two workspace model rows on the Models page: each names its choice and the
///     model it holds, Choose asks the window for the search dialog of that row, a picked
///     model lands on the row it was chosen for, and Clear returns a row to its unset
///     meaning.</summary>
public class ModelChoicesViewModelTests
{
  [Fact]
  public void Rows_Show_The_Two_Choices_And_What_An_Unset_Row_Means()
  {
    ModelChoicesViewModel vm = new(new WorkspaceModelChoices(
        SubAgentModel: new ModelSelectionEntry("openrouter/sub", ModelVendors.OpenRouter)));

    Assert.Equal(2, vm.Models.Count);
    Assert.Equal("Default Sub-Agent", vm.Models[0].Label);
    Assert.Equal("openrouter/sub (openrouter)", vm.Models[0].Caption);
    Assert.Equal("Narration model", vm.Models[1].Label);
    Assert.Contains("the session's own model", vm.Models[1].Caption, StringComparison.Ordinal);
  }

  [Fact]
  public void Choose_Asks_For_The_Dialog_Of_The_Row_That_Was_Clicked()
  {
    ModelChoicesViewModel vm = new();
    WorkspaceModelTarget? asked = null;
    vm.ModelPickRequested += (_, target) => asked = target;

    vm.ChooseCommand.Execute(WorkspaceModelTarget.Narration);

    Assert.Equal(WorkspaceModelTarget.Narration, asked);
  }

  [Fact]
  public void A_Picked_Model_Lands_On_The_Row_It_Was_Chosen_For()
  {
    ModelChoicesViewModel vm = new();

    vm.SetPickedModel(WorkspaceModelTarget.SubAgent,
        new ModelSelectionEntry("ornith/model", ModelVendors.Local));

    Assert.Equal("ornith/model (local)", vm.Models[0].Caption);
    Assert.Equal(new ModelSelectionEntry("ornith/model", ModelVendors.Local), vm.Choices.SubAgentModel);
    Assert.Null(vm.Choices.NarrationModel);
  }

  [Fact]
  public void A_Cancelled_Pick_Changes_Nothing()
  {
    ModelChoicesViewModel vm = new(new WorkspaceModelChoices(
        NarrationModel: new ModelSelectionEntry("openrouter/n")));

    vm.SetPickedModel(WorkspaceModelTarget.Narration, null);

    Assert.Equal("openrouter/n", vm.Models[1].Caption);
  }

  [Fact]
  public void Clear_Returns_A_Row_To_Its_Unset_Meaning()
  {
    ModelChoicesViewModel vm = new(new WorkspaceModelChoices(
        SubAgentModel: new ModelSelectionEntry("m/sub")));

    vm.ClearCommand.Execute(WorkspaceModelTarget.SubAgent);

    Assert.Contains("the workspace's main model", vm.Models[0].Caption, StringComparison.Ordinal);
    Assert.Null(vm.Choices.SubAgentModel);
  }
}
