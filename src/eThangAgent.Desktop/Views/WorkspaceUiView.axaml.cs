using System.ComponentModel;
using Avalonia.Controls;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's own UI, hosted as a tab.
///     <para>THE CONTROL IS A BROWSER, NOT A BRIDGE. Everything the page can do it does over
///     HTTP against the harness's own origin, so this view has no code of its own beyond
///     placing the browser and pointing it at the page the harness serves.</para>
///     <para>THE BROWSER IS CREATED WHEN THERE IS A PAGE. A WebView that exists before the
///     server is listening would start a browser engine for a tab nobody opened, and would be
///     handed a null address to navigate to.</para></summary>
internal sealed partial class WorkspaceUiView : UserControl
{
  private NativeWebView? _browser;
  private WorkspaceUiViewModel? _viewModel;

  /// <summary>Creates the view.</summary>
  public WorkspaceUiView() => InitializeComponent();

  /// <inheritdoc />
  protected override void OnDataContextChanged(EventArgs e)
  {
    base.OnDataContextChanged(e);

    _viewModel?.PropertyChanged -= OnViewModelChanged;
    _viewModel = DataContext as WorkspaceUiViewModel;
    _viewModel?.PropertyChanged += OnViewModelChanged;

    Sync();
  }

  /// <summary>Follows the page address: a new one navigates, and no address removes the
  ///     browser.</summary>
  private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(WorkspaceUiViewModel.PageAddress))
    {
      Sync();
    }
  }

  /// <summary>Points the browser at the page, creating it the first time there is one.
  ///     </summary>
  private void Sync()
  {
    Uri? address = _viewModel?.PageAddress;
    if (address is null)
    {
      if (_browser is not null)
      {
        _ = BrowserPane.Children.Remove(_browser);
        _browser = null;
      }

      return;
    }

    if (_browser is null)
    {
      _browser = new NativeWebView();
      BrowserPane.Children.Add(_browser);
    }

    _browser.Source = address;
  }
}
