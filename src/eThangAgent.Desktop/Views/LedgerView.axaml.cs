using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workbench's Ledger pane: the workspace's experiment ledgers, each with its
///     open-prediction count, and the records inside the open one.
///     <para>READ-ONLY: the ledger is written by sessions through the experiment tool, so the
///     only action here is opening one ledger's records.</para>
///     <para>FIRE-AND-FORGET BY DESIGN: the click is a database read, and blocking the click
///     handler on it would freeze the shell for the read's duration. The view-model records
///     its own refusal in LoadError, so there is no outcome here for a caller to act on.</para>
///     </summary>
internal partial class LedgerView : UserControl
{
  private LedgerViewViewModel? Vm => DataContext as LedgerViewViewModel;

  public LedgerView() => InitializeComponent();

  /// <summary>Opens one ledger's records.</summary>
  private void OnLedgerOpenClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: LedgerCardViewModel card } && Vm is { } vm)
    {
      _ = vm.SelectAsync(card, CancellationToken.None);
    }
  }
}
