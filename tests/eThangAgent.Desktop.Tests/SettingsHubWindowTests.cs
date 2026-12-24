using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

/// <summary>The unified settings window: one window with the model and workspace pages, a
///     desktop-sized frame, the sampling section last on the model page, and one Save that commits
///     each page the user visited.</summary>
[Trait("Category", "Process")]
public class SettingsHubWindowTests
{
  private const string Root = @"C:\workspace";

  private static ModelSettingsViewModel Model(Action<ModelSettingsSnapshot>? persist = null)
      => new(new SessionModelPreferences(), "openrouter", persist ?? (_ => { }));

  private static WorkspaceSettingsViewModel Workspace()
      => new(Root, [], [], []);

  [Fact]
  public void TheHub_RequiresAtLeastOnePage()
  {
    _ = Assert.Throws<ArgumentException>(() => new SettingsHubViewModel(null, null, SettingsPage.Model));
    _ = Assert.Throws<ArgumentException>(() => new SettingsHubViewModel(null, Workspace(), SettingsPage.Model));
    _ = Assert.Throws<ArgumentException>(() => new SettingsHubViewModel(Model(), null, SettingsPage.Workspace));
  }

  [AvaloniaFact]
  public void TheWindow_OpensOnTheRequestedPage()
  {
    SettingsHubViewModel hub = new(Model(), Workspace(), SettingsPage.Model);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    bool modelVisible = window.GetControl<ScrollViewer>("ModelPageScroll").IsVisible;
    bool workspaceVisible = window.GetControl<ScrollViewer>("WorkspacePageScroll").IsVisible;
    window.Close();

    Assert.True(modelVisible);
    Assert.False(workspaceVisible);
  }

  [AvaloniaFact]
  public void SwitchingPages_ShowsTheOtherPage()
  {
    SettingsHubViewModel hub = new(Model(), Workspace(), SettingsPage.Model);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    window.GetControl<Button>("WorkspacePageButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    bool modelVisible = window.GetControl<ScrollViewer>("ModelPageScroll").IsVisible;
    bool workspaceVisible = window.GetControl<ScrollViewer>("WorkspacePageScroll").IsVisible;
    window.GetControl<Button>("ModelPageButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    bool backToModel = window.GetControl<ScrollViewer>("ModelPageScroll").IsVisible;
    window.Close();

    Assert.False(modelVisible);
    Assert.True(workspaceVisible);
    Assert.True(backToModel);
  }

  [AvaloniaFact]
  public void TheWindow_IsDesktopSized()
  {
    Views.SettingsHubWindow window = new(new SettingsHubViewModel(Model(), Workspace(), SettingsPage.Model));
    window.Show();
    Dispatcher.UIThread.RunJobs();
    double width = window.Width;
    double height = window.Height;
    bool resizable = window.CanResize;
    window.Close();

    Assert.True(width >= 900, $"the settings window opens at {width} wide");
    Assert.True(height >= 700, $"the settings window opens at {height} tall");
    Assert.True(resizable);
  }

  [AvaloniaFact]
  public void TheSamplingSection_IsLastOnTheModelPage()
  {
    Views.SettingsHubWindow window = new(new SettingsHubViewModel(Model(), Workspace(), SettingsPage.Model));
    window.Show();
    Dispatcher.UIThread.RunJobs();

    StackPanel page = window.GetControl<StackPanel>("ModelPageContent");
    Border sampling = window.GetControl<Border>("SamplingCard");
    Control last = Assert.IsType<Border>(page.Children[^1]);
    ItemsControl knobs = window.GetControl<ItemsControl>("KnobList");
    bool knobsInsideSampling = sampling.GetVisualDescendants().OfType<ItemsControl>().Contains(knobs);
    window.Close();

    Assert.Same(sampling, last);
    Assert.True(knobsInsideSampling, "the sampling knobs must render inside the sampling card");
  }

  [AvaloniaFact]
  public void Save_CommitsOnlyTheVisitedPages()
  {
    bool modelPersisted = false;
    ModelSettingsViewModel model = Model(_ => modelPersisted = true);
    SettingsHubViewModel hub = new(model, Workspace(), SettingsPage.Workspace);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    SettingsHubResult? result = null;
    hub.Saved += (_, saved) => result = saved;
    window.GetControl<Button>("SaveButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    window.Close();

    Assert.False(modelPersisted, "the model page was never visited, so its settings must not be written");
    Assert.NotNull(result);
    Assert.Null(result.Model);
    Assert.NotNull(result.Workspace);
  }

  [AvaloniaFact]
  public void Save_CommitsBothPages_WhenBothWereVisited()
  {
    bool modelPersisted = false;
    ModelSettingsViewModel model = Model(_ => modelPersisted = true);
    SettingsHubViewModel hub = new(model, Workspace(), SettingsPage.Model);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    window.GetControl<Button>("WorkspacePageButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    SettingsHubResult? result = null;
    hub.Saved += (_, saved) => result = saved;
    window.GetControl<Button>("SaveButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    window.Close();

    Assert.True(modelPersisted);
    Assert.NotNull(result);
    Assert.NotNull(result.Model);
    Assert.NotNull(result.Workspace);
  }

  [AvaloniaFact]
  public void AnInvalidKnob_BlocksSave_WhileTheModelPageWasVisited()
  {
    ModelSettingsViewModel model = Model();
    SettingsHubViewModel hub = new(model, Workspace(), SettingsPage.Model);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    model.SetKnob(ModelSettingsViewModel.KnobTemperature, "5");
    Dispatcher.UIThread.RunJobs();
    bool canSave = window.GetControl<Button>("SaveButton").IsEffectivelyEnabled;
    bool errorVisible = window.GetControl<TextBlock>("ValidationErrorText").IsVisible;
    window.Close();

    Assert.False(canSave);
    Assert.True(errorVisible);
  }

  [AvaloniaFact]
  public void TheModelsPage_RendersTheWorkspaceModelRows()
  {
    ModelChoicesViewModel choices = new(new WorkspaceModelChoices(
        NarrationModel: new ModelSelectionEntry("ornith/model", ModelVendors.Local)));
    SettingsHubViewModel hub = new(Model(), Workspace(), SettingsPage.Model, choices);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ItemsControl list = window.GetControl<ItemsControl>("WorkspaceModelList");
    int rows = list.ItemCount;
    window.Close();

    Assert.Same(choices.Models, list.ItemsSource);
    Assert.Equal(2, rows);
  }

  [AvaloniaFact]
  public void Save_PersistsTheWorkspaceModelChoices_WhenTheModelsPageWasVisited()
  {
    ModelChoicesViewModel choices = new();
    choices.SetPickedModel(WorkspaceModelTarget.Narration,
        new ModelSelectionEntry("ornith/model", ModelVendors.Local));
    WorkspaceModelChoices? persisted = null;
    SettingsHubViewModel hub = new(Model(), Workspace(), SettingsPage.Model, choices,
        saved => persisted = saved);
    Views.SettingsHubWindow window = new(hub);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    window.GetControl<Button>("SaveButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    window.Close();

    Assert.NotNull(persisted);
    Assert.Equal(new ModelSelectionEntry("ornith/model", ModelVendors.Local), persisted.NarrationModel);
  }

  [AvaloniaFact]
  public void TheModelSearchDialog_Returns_TheSelectedModel_AndNothingWhenNoneIsSelected()
  {
    ModelPickerViewModel picker = new((_, _) => Task.FromResult(
        Result.Success<IReadOnlyList<ModelProviderEntry>>([])), []);
    Views.ModelSearchWindow window = new("Choose the narration model", picker);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ModelSelectionEntry? nothingPicked = window.PickedForTest();
    picker.SelectedRow = new ModelPickerRow("ornith/model", ModelVendors.Local,
        "Local — ornith/model", "detail", [], null, null);
    ModelSelectionEntry? picked = window.PickedForTest();
    string title = window.Title!;
    window.Close();

    Assert.Null(nothingPicked);
    Assert.Equal(new ModelSelectionEntry("ornith/model", ModelVendors.Local), picked);
    Assert.Equal("Choose the narration model", title);
  }
}
