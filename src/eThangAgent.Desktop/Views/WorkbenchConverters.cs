using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Views;

/// <summary>Converters for the workbench strip (issue #8) and its git view (issue #9).
///     Small and local to the view: they carry presentation decisions (which icon looks
///     active, how unavailable reads, what colour a diff line is) that no view-model
///     should own.</summary>
internal static class WorkbenchConverters
{
  /// <summary>Active icon background: a subtle highlight, transparent otherwise.</summary>
  public static readonly IValueConverter ActiveIconBackground =
      new FuncValueConverter<bool, IBrush>(active =>
          active ? new SolidColorBrush(Color.Parse("#334C8CFF")) : Brushes.Transparent);

  /// <summary>Unavailable icons render dimmed (0.35) so 'not built yet' is visible
  ///     before the click rather than after it.</summary>
  public static readonly IValueConverter AvailabilityOpacity =
      new FuncValueConverter<bool, double>(available => available ? 1.0 : 0.35);

  /// <summary>Non-zero count shows its element; zero hides it. Used for section
  ///     headers that should not appear over an empty list.</summary>
  public static readonly IValueConverter CountToVisibility =
      new FuncValueConverter<int, bool>(count => count > 0);

  /// <summary>A live run reads at full strength and a settled one is dimmed, so the run list
  ///     says which run can still move without a reader parsing the status word.
  ///     <para>COLOUR IS THE SECOND CUE: the status word is on the same line, so a reader who
  ///     cannot distinguish the opacity still gets the fact.</para></summary>
  public static readonly IValueConverter LiveRunOpacity =
      new FuncValueConverter<bool, double>(live => live ? 1.0 : 0.55);

  /// <summary>A script's own progress line renders at full strength and a step boundary is
  ///     dimmed, so the narrative the workflow wrote stands out from the bookkeeping around it.
  ///     <para>OPACITY IS THE SECOND CUE: the kind is printed on the same row, so a reader who
  ///     cannot distinguish the weight still gets the fact.</para></summary>
  public static readonly IValueConverter MessageOpacity =
      new FuncValueConverter<bool, double>(isMessage => isMessage ? 0.95 : 0.62);

  /// <summary>The ledger line colour (issue #318 D3): a REFUTED verdict is amber-red, because it
  ///     is the highest-value record in a ledger - it is what stops the next session spending
  ///     budget on something already disproved - and it must be scannable rather than buried in
  ///     a chronological list.
  ///     <para>COLOUR IS THE SECOND CUE, never the only one: a refuted verdict also carries its
  ///     own marker glyph and its own card class, so a reader who cannot distinguish the hue
  ///     still gets the fact.</para></summary>
  public static readonly IValueConverter LedgerLineBrush =
      new FuncValueConverter<LedgerLineViewModel, IBrush>(line =>
          line is null ? Brushes.Transparent : LedgerLineColor(line));

  /// <summary>The ledger line's brush. A separate method rather than an inline conditional: a
  ///     refuted verdict outranks its kind, and folding that precedence into the null check
  ///     would hide the one rule the colour exists to express.</summary>
  /// <param name="line">The line being coloured.</param>
  private static IBrush LedgerLineColor(LedgerLineViewModel line) =>
      line.IsRefuted ? new SolidColorBrush(Color.Parse("#FF8A65")) : LedgerKindColor(line.Kind);

  /// <summary>The colour a record kind renders as, once the refuted verdict's precedence is
  ///     settled. Its own method so neither the precedence nor the kind set has to carry the
  ///     other's complexity.</summary>
  /// <param name="kind">The record kind.</param>
  private static IBrush LedgerKindColor(ExperimentRecordKind kind) => kind switch
  {
    ExperimentRecordKind.Hypothesis => new SolidColorBrush(Color.Parse("#B9C2D4")),
    ExperimentRecordKind.Prediction => new SolidColorBrush(Color.Parse("#6F8FC9")),
    ExperimentRecordKind.Verdict => new SolidColorBrush(Color.Parse("#5FD18B")),
    ExperimentRecordKind.Observation => new SolidColorBrush(Color.Parse("#B9C2D4")),
    ExperimentRecordKind.Conclusion => new SolidColorBrush(Color.Parse("#FFB454")),
    ExperimentRecordKind.Skip => new SolidColorBrush(Color.Parse("#B9C2D4")),
    ExperimentRecordKind.Unrecognized => new SolidColorBrush(Color.Parse("#8A8A8A")),
    _ => Brushes.Transparent,
  };

  /// <summary>The expand/collapse button's label, derived from the state it toggles rather than
  ///     held beside it - a label and a flag that can disagree is one of them lying.</summary>
  public static readonly IValueConverter ExpandLabel =
      new FuncValueConverter<bool, string>(expanded => expanded ? "Hide steps" : "Show steps");

  /// <summary>The Files view's image source: PNG bytes decoded once per selection. Null bytes
  ///     yield no image, so a viewer whose image has not loaded yet draws nothing rather than
  ///     throwing.</summary>
  public static readonly IValueConverter PngBytes =
      new FuncValueConverter<byte[]?, Bitmap?>(bytes => bytes is { Length: > 0 } ? new Bitmap(new MemoryStream(bytes)) : null);

  /// <summary>A Word block's weight: a title, a subtitle, and every heading are drawn bold.</summary>
  public static readonly IValueConverter BoldWeight =
      new FuncValueConverter<bool, FontWeight>(bold => bold ? FontWeight.SemiBold : FontWeight.Normal);

  /// <summary>A Word block's face: a table row is drawn in the monospace face so its cells line
  ///     up.</summary>
  public static readonly IValueConverter BlockFont =
      new FuncValueConverter<bool, FontFamily>(monospace => monospace
          ? new FontFamily("Consolas, Courier New")
          : FontFamily.Default);

}
