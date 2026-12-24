using System.Text;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>Renders the watcher's change entries into the model-facing 'changed since your
///     last look' section: one line per change, one row per added or removed element, and a
///     transient line when an element appeared and disappeared before the model looked.</summary>
public static class ChangeSummaryRenderer
{
  /// <summary>Renders the entries, or an empty string when there are none.</summary>
  public static string Render(IReadOnlyList<ChangeEntry> entries)
  {
    ArgumentNullException.ThrowIfNull(entries);
    if (entries.Count == 0)
    {
      return "";
    }

    StringBuilder text = new();
    _ = text.Append("changed since your last look (")
        .Append(entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Append(entries.Count == 1 ? " change" : " changes").Append("):");
    foreach (ChangeEntry entry in entries)
    {
      _ = text.Append('\n').Append("  ").Append(entry.StateId).Append(": ").Append(Detail(entry));
      if (entry.Narration is { Length: > 0 } narration)
      {
        _ = text.Append("\n    what changed: ").Append(narration);
      }
      else if (entry.NarrationProblem is { Length: > 0 } problem)
      {
        _ = text.Append("\n    what changed: (no sentence: ").Append(problem).Append(')');
      }

      foreach (LedgerElementRef element in entry.Added)
      {
        _ = text.Append("\n    + ").Append(Row(element));
      }

      foreach (LedgerElementRef element in entry.Removed)
      {
        _ = text.Append("\n    - ").Append(Row(element));
      }

      if (entry.Transient)
      {
        _ = text.Append("\n    transient: an element appeared and disappeared while you were thinking");
      }
    }

    return text.ToString();
  }

  /// <summary>The detail after the state id: what the change did to the element table
  ///     and what the pixel comparison showed.</summary>
  private static string Detail(ChangeEntry entry)
  {
    List<string> parts = [];
    if (entry.Added.Count > 0 || entry.Removed.Count > 0)
    {
      parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
          $"{entry.Added.Count} added, {entry.Removed.Count} removed"));
    }

    if (entry.Raster is { } raster)
    {
      parts.Add(RasterClause(raster));
    }

    return string.Join(", ", parts);
  }

  /// <summary>What the pixel comparison showed: a resize, or the share of the window that
  ///     changed.</summary>
  private static string RasterClause(RasterChange raster) => raster.Resized
      ? "the window's size changed"
      : string.Create(System.Globalization.CultureInfo.InvariantCulture,
          $"pixels changed, about {Math.Round(raster.Fraction * 100)}% of the window");

  private static string Row(LedgerElementRef element) =>
      element.Title.Length == 0
          ? element.Role
          : element.Role + " \"" + element.Title + "\"";
}
