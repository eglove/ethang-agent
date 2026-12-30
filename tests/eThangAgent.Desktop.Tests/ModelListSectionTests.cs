using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Desktop.Tests;

/// <summary>The rendered Model section: the numbered list, its buttons, and the mode dropdown.
///     The view-model's own state is not the claim here - these tests read the CONTROLS, because
///     the defects this section has had were binding round trips (an ItemsSource swap clearing a
///     selection, a button whose CanExecute never requeries) rather than mistakes in the
///     view-model.</summary>
[Trait("Category", "Process")]
public class ModelListSectionTests
{
  private const string Alpha = "alpha/model";
  private const string Beta = "beta/model";

  private static ModelProviderEntry Entry(string modelId, int context = 200_000) => new(
      modelId, "ProviderA", 0.000003m, null, 0.000015m, context, 8192,
      SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
      IntelligenceScore: null, CodingScore: null, AgenticScore: null, LatencyMs: null,
      ThroughputTokensPerSec: null, Description: null);

  private static ModelSettingsViewModel Settings(params string[] currentModelIds)
      => new(
          new SessionModelPreferences(), "openrouter",
          persist: _ => { },
          modelSection: new ModelSectionSeams(
              (_, _) => Task.FromResult(Result.Success<IReadOnlyList<ModelProviderEntry>>(
                  [Entry(Alpha), Entry(Beta)])),
              [.. currentModelIds.Select(id => new ModelSelectionEntry(id))]));

  /// <summary>Shows the window and pumps until the catalog load has landed, so every assertion
  ///     reads a settled render rather than a race.</summary>
  private static async Task<Views.SettingsHubWindow> ShowAsync(ModelSettingsViewModel vm)
  {
    Views.SettingsHubWindow window = new(new SettingsHubViewModel(vm, null, SettingsPage.Model));
    window.Show();
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (DateTimeOffset.UtcNow < deadline && vm.ModelSection!.IsLoading)
    {
      await Dispatcher.UIThread.InvokeAsync(() => { });
    }

    return window;
  }

  [AvaloniaFact]
  public async Task TheNumberedList_RendersOneRowPerSelectionEntry()
  {
    ModelSettingsViewModel vm = Settings(Alpha, Beta);
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    ListBox list = window.FindControl<ListBox>("SelectedModelList")!;
    int rows = list.ItemCount;
    window.Close();

    Assert.Equal(2, rows);
    Assert.Equal(2, vm.ModelSection!.SelectedModels.Count);
  }

  [AvaloniaFact]
  public async Task TheAddButton_IsAlwaysEnabled_AndRaisesTheAddRequest()
  {
    // The button opens the model chooser, so it is actionable with any list, and the request is
    // what the window answers by showing the chooser.
    ModelSettingsViewModel vm = Settings("gone/model");
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    Button add = window.FindControl<Button>("AddModelButton")!;
    int requests = 0;
    vm.ModelSection!.AddModelRequested += (_, _) => requests++;
    bool enabled = add.IsEffectivelyEnabled;
    add.Command!.Execute(null);
    await Dispatcher.UIThread.InvokeAsync(() => { });
    window.Close();

    Assert.True(enabled);
    Assert.Equal(1, requests);
  }

  [AvaloniaFact]
  public async Task PickingAModel_AppendsANumberedRowToTheRenderedList()
  {
    // The chooser's Use returns a model and vendor; the section appends it last and the rendered
    // list is where the user reads the order.
    ModelSettingsViewModel vm = Settings(Alpha);
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    vm.ModelSection!.AddPicked(new ModelSelectionEntry(Beta, ModelVendors.OpenRouter));
    await Dispatcher.UIThread.InvokeAsync(() => { });
    ListBox list = window.FindControl<ListBox>("SelectedModelList")!;
    int rows = list.ItemCount;
    string[] rendered = [.. vm.ModelSection.SelectedModels.Select(row => $"{row.Position}:{row.ModelId}")];
    window.Close();

    Assert.Equal(2, rows);
    Assert.Equal([$"1:{Alpha}", $"2:{Beta}"], rendered);
  }

  [AvaloniaFact]
  public async Task EveryListCommand_IsReachableFromTheWindow()
  {
    // The four commands the section's buttons bind are declared on the view-model and MUST reach the
    // controls: a command the window cannot find is a button that does nothing, silently.
    ModelSettingsViewModel vm = Settings(Alpha, Beta);
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    vm.ModelSection!.SelectedModel = vm.ModelSection.SelectedModels[1];
    await Dispatcher.UIThread.InvokeAsync(() => { });
    Button add = window.FindControl<Button>("AddModelButton")!;
    Button up = window.FindControl<Button>("MoveUpButton")!;
    Button down = window.FindControl<Button>("MoveDownButton")!;
    Button remove = window.FindControl<Button>("RemoveModelButton")!;
    window.Close();

    Assert.Same(vm.ModelSection.AddModelCommand, add.Command);
    Assert.Same(vm.ModelSection.MoveUpCommand, up.Command);
    Assert.Same(vm.ModelSection.MoveDownCommand, down.Command);
    Assert.Same(vm.ModelSection.RemoveModelCommand, remove.Command);
  }

  [AvaloniaFact]
  public async Task RemovingEveryRowButOne_LeavesTheRemoveButtonRefusingAndTheReasonShown()
  {
    ModelSettingsViewModel vm = Settings(Alpha, Beta);
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    vm.ModelSection!.SelectedModel = vm.ModelSection.SelectedModels[1];
    await Dispatcher.UIThread.InvokeAsync(() => { });
    window.FindControl<Button>("RemoveModelButton")!.Command!.Execute(null);
    await Dispatcher.UIThread.InvokeAsync(() => { });
    window.FindControl<Button>("RemoveModelButton")!.Command!.Execute(null);
    await Dispatcher.UIThread.InvokeAsync(() => { });
    int rows = window.FindControl<ListBox>("SelectedModelList")!.ItemCount;
    string? reason = vm.ModelSection.SelectionError;
    window.Close();

    Assert.Equal(1, rows);
    Assert.Contains("At least one model", reason!, StringComparison.Ordinal);
  }

  [AvaloniaFact]
  public async Task EveryControlTheSectionOffers_IsReachableInTheWindow_AndTheEmbeddedChooserIsGone()
  {
    // The numbered list fills the card, the add button opens the shared chooser, and the mode
    // dropdown sits beside the list. The old right-hand catalog search and list are removed; the
    // whole form stays inside the window's scroll viewer so no fixed height can hide anything.
    ModelSettingsViewModel vm = Settings(Alpha);
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    string[] required =
    [
      "SelectedModelList", "AddModelButton", "MoveUpButton", "MoveDownButton", "RemoveModelButton",
      "ModeBox", "ModeCaptionLine", "VariantBox", "VariantCaptionLine", "CheapestSentenceLine",
      "RetentionBox", "RetentionCaptionLine", "LoadErrorLine",
    ];
    List<string> missing = [.. required.Where(name => window.FindControl<Control>(name) is null)];
    bool chooserGone = window.FindControl<Control>("ModelSearchBox") is null
        && window.FindControl<Control>("ModelList") is null;
    bool scrollable = window.GetVisualDescendants().OfType<ScrollViewer>().Any();
    window.Close();

    Assert.Empty(missing);
    Assert.True(chooserGone, "the right-side catalog chooser must no longer be in the window");
    Assert.True(scrollable, "the form must stay inside a scroll viewer so a small window cannot hide it");
  }

  [AvaloniaFact]
  public async Task TheModeDropdown_OffersBothModes_AndUpdatesItsCaption()
  {
    ModelSettingsViewModel vm = Settings(Alpha);
    Views.SettingsHubWindow window = await ShowAsync(vm).ConfigureAwait(true);
    ComboBox box = window.FindControl<ComboBox>("ModeBox")!;
    TextBlock caption = window.FindControl<TextBlock>("ModeCaptionLine")!;
    string[] modes = [.. vm.ModelSection!.ModeOptions.Select(option => option.DisplayName)];
    vm.ModelSection.SelectedModeOption = vm.ModelSection.ModeOptions
        .First(option => option.Mode == ModelListMode.RoundRobin);
    await Dispatcher.UIThread.InvokeAsync(() => { });
    string captionText = caption.Text ?? string.Empty;
    object? selected = box.SelectedItem;
    window.Close();

    Assert.Equal(["Priority", "Round Robin"], modes);
    Assert.Same(vm.ModelSection.SelectedModeOption, selected);
    Assert.Contains("next model", captionText, StringComparison.Ordinal);
  }
}
