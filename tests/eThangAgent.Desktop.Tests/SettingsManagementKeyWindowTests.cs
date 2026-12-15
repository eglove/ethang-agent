using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;

namespace eThangAgent.Desktop.Tests;

/// <summary>The management key field lives in the settings modal's API Keys tab,
///     masked like the model key and sharing the reveal toggle.</summary>
[Trait("Category", "Process")]
public class SettingsManagementKeyWindowTests
{
  [AvaloniaFact]
  public void Management_Key_Box_Lives_In_The_Api_Keys_Tab()
  {
    SettingsWindow window = new(new SettingsValues
    {
      OpenRouterKey = "sk-or-v1-abc",
      OpenRouterManagementKey = "sk-or-mng-1",
    });
    window.Show();
    window.GetControl<Button>("ApiKeysPageButton").Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
    TextBox box = window.GetControl<TextBox>("OpenRouterManagementKeyBox");
    Assert.Equal("sk-or-mng-1", box.Text);
    Assert.True(window.GetControl<Control>("ApiKeysPageScroll").IsVisible);
  }
}
