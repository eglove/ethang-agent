using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The skills dialog: the built-in skills and the installed ones, with where each
///     lives and a removal for the installed ones. The view owns window mechanics only;
///     state and guards live in the view-model.</summary>
internal partial class SkillsWindow : Window
{
  public SkillsWindow() => InitializeComponent();

  public SkillsWindow(SkillsViewModel vm) : this()
  {
    DataContext = vm;
    Opened += (_, _) => _ = vm.LoadAsync();
  }

  private void OnClose(object? sender, RoutedEventArgs e) => Close(null);
}
