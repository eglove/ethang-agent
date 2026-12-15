using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Ledger tab, asserted against the real rendered tree: the ledger list sits beside
///     the open ledger's records, a click on a ledger row opens it and marks it selected, and a
///     refuted verdict carries its own class.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class LedgerViewRenderingTests
{
  private const string SampleLedger =
      "hypothesis 1: the cache is warm\n" +
      "prediction 1 (hypothesis 1): a second read is instant \u2014 falsified by: time it\n" +
      "verdict 1 (prediction 1): refuted \u2014 4.2s cold, 4.1s warm\n" +
      "observation 1: the cold read dominates";

  /// <summary>The control's origin in the window's coordinates, so two panes in different
  ///     containers can be compared.
  ///     </summary>
  private static Point OriginIn(Visual visual, Visual root) =>
      visual.TranslatePoint(default, root)
          ?? throw new InvalidOperationException("the control is not in the visual tree");

  private static Window Show(AgentTabViewModel tab)
  {
    // The view is selected before the window shows, so the first layout pass measures the
    // visible pane and its bounds are readable.
    tab.Workbench.Select(WorkspaceView.Ledger);
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return window;
  }

  /// <summary>A click on a ledger row opens it: its records render beside the list, verbatim, and
  ///     the open row carries the selected class.</summary>
  [AvaloniaFact]
  public void ClickingALedgerRow_RendersItsRecordsBesideTheList()
  {
    AgentTabViewModel tab = TestFixtures.CreateTabWithLedgers(
        new Dictionary<string, string> { ["sci.318-ledger-view/ledger"] = SampleLedger });
    Window window = Show(tab);
    try
    {
      tab.Workbench.Ledgers.RefreshAsync(TestContext.Current.CancellationToken)
          .GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      ItemsControl cards = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "LedgerCardList");
      Assert.True(cards.IsEffectivelyVisible, "the ledger list must render");
      Assert.Equal(1, cards.ItemCount);

      Button row = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is LedgerCardViewModel);
      row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Dispatcher.UIThread.RunJobs();

      ItemsControl records = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "LedgerRecordList");
      Assert.True(records.IsEffectivelyVisible, "the records must render");
      Assert.Equal(SampleLedger.Split('\n').Length, records.ItemCount);
      Point list = OriginIn(cards, window);
      Point recordsAt = OriginIn(records, window);
      Assert.True(recordsAt.X > list.X,
          $"the records must sit right of the ledger list: records {recordsAt.X:F0} vs list {list.X:F0}");

      Button open = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is LedgerCardViewModel);
      Assert.True(open.Classes.Contains("selected"),
          "the open ledger's row must carry the selected class");

      Border refuted = Assert.Single(window.GetVisualDescendants().OfType<Border>(),
          border => border.Classes.Contains("ledger-refuted"));
      Assert.Contains("refuted", ((LedgerLineViewModel)refuted.DataContext!).Text,
          StringComparison.Ordinal);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>The detail header names the open ledger with its counts, so a reader knows which
  ///     ledger the records belong to without looking back at the list.</summary>
  [AvaloniaFact]
  public void TheOpenLedger_IsNamedInTheDetailHeader()
  {
    AgentTabViewModel tab = TestFixtures.CreateTabWithLedgers(
        new Dictionary<string, string> { ["sci.318-ledger-view/ledger"] = SampleLedger });
    Window window = Show(tab);
    try
    {
      tab.Workbench.Ledgers.RefreshAsync(TestContext.Current.CancellationToken)
          .GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();
      tab.Workbench.Ledgers.SelectAsync(tab.Workbench.Ledgers.Ledgers[0],
          TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      TextBlock heading = window.GetVisualDescendants().OfType<TextBlock>()
          .First(block => block.Text == "318-ledger-view");
      Assert.True(heading.IsEffectivelyVisible, "the open ledger's slug must render in the header");
      TextBlock counts = window.GetVisualDescendants().OfType<TextBlock>()
          .First(block => block.Text is not null
              && block.Text.Contains("open prediction(s)", StringComparison.Ordinal));
      Assert.True(counts.IsEffectivelyVisible, "the open ledger's counts must render in the header");
    }
    finally
    {
      window.Close();
    }
  }
}
