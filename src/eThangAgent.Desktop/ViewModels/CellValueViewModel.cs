using System.Globalization;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One cell's whole value, shown in its own window: the text, the column it came
///     from, and the language its highlighting is chosen by.</summary>
internal sealed class CellValueViewModel
{
  /// <summary>Builds the window's model from the cell the grid's button carries.</summary>
  /// <param name="cell">The cell whose whole value is shown.</param>
  public CellValueViewModel(DatabaseCellViewModel cell)
  {
    ArgumentNullException.ThrowIfNull(cell);
    ColumnName = cell.ColumnName;
    Text = cell.FullText;
    LanguageExtension = CellLanguage.Detect(cell.FullText);
    Heading = string.Create(CultureInfo.InvariantCulture,
        $"{ColumnName} \u00B7 {Text.Length:N0} chars \u00B7 {CellLanguage.DisplayName(LanguageExtension)}");
    Title = string.Create(CultureInfo.InvariantCulture, $"{ColumnName} \u2014 {Text.Length:N0} chars");
  }

  /// <summary>The column the value was read from.</summary>
  public string ColumnName { get; }

  /// <summary>The value in full, as the cell holds it.</summary>
  public string Text { get; }

  /// <summary>The extension whose grammar colours the text, or null for plain text.</summary>
  public string? LanguageExtension { get; }

  /// <summary>The line over the text: the column, the length, and the language.</summary>
  public string Heading { get; }

  /// <summary>The window's title.</summary>
  public string Title { get; }
}
