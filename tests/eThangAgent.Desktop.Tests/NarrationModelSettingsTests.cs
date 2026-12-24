using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Settings Agents-tab narration-model field: the model the change narration
///     is asked through, prefilled from the stored value and saved trimmed, with a blank
///     field meaning the session model serves.</summary>
public class NarrationModelSettingsTests
{
  [Fact]
  public void NarrationModel_Prefills_AndSavesTrimmed()
  {
    SettingsViewModel vm = new(new SettingsValues { NarrationModelText = " vendor/cheap-model " });
    Assert.Equal(" vendor/cheap-model ", vm.NarrationModelText);

    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;
    vm.SaveCommand.Execute(null);

    Assert.NotNull(saved);
    Assert.Equal("vendor/cheap-model", saved.NarrationModelText);
  }

  [Fact]
  public void NarrationModel_Blank_IsCleared()
  {
    SettingsViewModel vm = new(new SettingsValues { NarrationModelText = "   " });
    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;
    vm.SaveCommand.Execute(null);

    Assert.NotNull(saved);
    Assert.Null(saved.NarrationModelText);
  }
}
