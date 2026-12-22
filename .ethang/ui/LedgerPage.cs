using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkspaceUi.ACL;

/// <summary>The Ledger page: the workspace's experiment ledgers on the left, and the records of
///     the ledger that is selected on the right.</summary>
internal sealed class LedgerPage : UserControl, IPage
{
  private readonly IWorkspaceUiContext _context;
  private readonly StackPanel _ledgers = new() { Spacing = 6 };
  private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeight.SemiBold };
  private readonly StackPanel _records = new() { Spacing = 4 };

  public LedgerPage(IWorkspaceUiContext context)
  {
    _context = context;

    Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("320,*") };
    Border left = new()
    {
      Margin = new Thickness(16, 8, 0, 8),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Ui.Edge,
      Background = Ui.Fill,
      Child = new ScrollViewer { Content = _ledgers },
    };
    Border right = new()
    {
      Margin = new Thickness(12, 8, 16, 8),
      Padding = new Thickness(14),
      CornerRadius = new CornerRadius(8),
      BorderThickness = new Thickness(1),
      BorderBrush = Ui.Edge,
      Background = Ui.Fill,
      Child = new ScrollViewer
      {
        Content = new StackPanel
        {
          Spacing = 6,
          Children = { _title, _records },
        },
      },
    };
    Grid.SetColumn(left, 0);
    Grid.SetColumn(right, 1);
    grid.Children.Add(left);
    grid.Children.Add(right);
    Content = grid;

    _title.Text = "Ledger";
    _records.Children.Add(Ui.Line("Select a ledger to read its records.", 0.7));
  }

  /// <inheritdoc />
  public bool Loaded { get; private set; }

  /// <inheritdoc />
  public async Task LoadAsync()
  {
    Loaded = true;
    _ledgers.Children.Clear();
    Result<IReadOnlyList<LedgerSummary>> ledgers = await _context.Ledger.ListAsync(
        CancellationToken.None);
    if (!ledgers.IsSuccess)
    {
      _ledgers.Children.Add(Ui.Line(ledgers.Error!.Message, 0.8));
      return;
    }

    if (ledgers.Value!.Count == 0)
    {
      _ledgers.Children.Add(Ui.Line("No experiment ledgers yet.", 0.7));
      return;
    }

    foreach (LedgerSummary ledger in ledgers.Value!)
    {
      LedgerSummary captured = ledger;
      _ledgers.Children.Add(Ui.RowButton(
          ledger.Slug + "  -  " + ledger.RecordCount.ToString(CultureInfo.InvariantCulture)
              + " records, " + ledger.OpenPredictions.ToString(CultureInfo.InvariantCulture)
              + " open predictions",
          () => ShowAsync(captured)));
    }
  }

  /// <summary>Shows one ledger's records.</summary>
  public async Task ShowAsync(LedgerSummary ledger)
  {
    _title.Text = "Ledger  " + ledger.Slug;
    _records.Children.Clear();

    Result<ExperimentLedgerSnapshot> snapshot = await _context.Ledger.ReadAsync(
        ledger.Key, CancellationToken.None);
    if (!snapshot.IsSuccess)
    {
      _records.Children.Add(Ui.Line(snapshot.Error!.Message, 0.8));
      return;
    }

    _records.Children.Add(Ui.Line(snapshot.Value!.RecordCount.ToString(CultureInfo.InvariantCulture)
        + " records, " + snapshot.Value.OpenPredictions.ToString(CultureInfo.InvariantCulture)
        + " open predictions", 0.7));
    foreach (ExperimentLedgerLine line in snapshot.Value.Lines)
    {
      _records.Children.Add(Ui.Line(line.Raw, line.IsRefuted ? 1 : 0.85));
    }
  }
}
