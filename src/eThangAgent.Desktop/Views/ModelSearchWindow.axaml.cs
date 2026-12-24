using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;

namespace eThangAgent.Desktop.Views;

/// <summary>The model search dialog one workspace model row is picked from: the title names
///     the choice the pick is for, the list is the merged catalog across the configured
///     vendors, and Use returns the selected model with the vendor that serves it. Cancel
///     returns null, which leaves the row as it was.</summary>
internal partial class ModelSearchWindow : Window
{
  private readonly ModelPickerViewModel? _picker;

  public ModelSearchWindow() => InitializeComponent();

  public ModelSearchWindow(string title, ModelPickerViewModel picker) : this()
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(title);
    ArgumentNullException.ThrowIfNull(picker);
    _picker = picker;
    DataContext = picker;
    Title = title;
    Opened += (_, _) => _ = picker.LoadAsync();
  }

  /// <summary>Returns the selected model, or null when nothing is selected.</summary>
  private void OnUse(object? sender, RoutedEventArgs e)
  {
    if (PickedForTest() is { } picked)
    {
      Close(picked);
    }
  }

  /// <summary>Test seam: the model the Use button would return, so a headless test exercises
  ///     the dialog's result without a modal loop.</summary>
  internal ModelSelectionEntry? PickedForTest()
      => _picker?.SelectedRow is { ModelId: { } modelId } row
          ? new ModelSelectionEntry(modelId, row.Vendor)
          : null;

  private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
