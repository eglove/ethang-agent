using System.Text.Json;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>One window's raster as the broker sampled it: the raster's pixel size, the grid
///     the samples were taken on, and one RGB triple per grid cell in row-major order.</summary>
#pragma warning disable CA1819 // Named decision: the colours are one wire payload compared cell for cell; a copy per read allocates for nothing.
public sealed record RasterSample(int Width, int Height, int Columns, int Rows, byte[] Rgb)
#pragma warning restore CA1819
{
  /// <summary>How many cells the grid holds.</summary>
  public int Count => Columns * Rows;

  /// <summary>Parses a raster_sample object; null when a key is missing, a number is not
  ///     positive, or the colours are not one RGB triple per cell.</summary>
  internal static RasterSample? From(JsonElement el)
  {
    if (el.ValueKind != JsonValueKind.Object || Header(el) is not { } header)
    {
      return null;
    }

    byte[]? rgb = Colours(Wire.Str(el, "data"), header.Columns * header.Rows);
    return rgb is null
        ? null
        : new RasterSample(header.Width, header.Height, header.Columns, header.Rows, rgb);
  }

  /// <summary>The grid's four positive integers: the raster's pixel size and the cell
  ///     counts. Null when any of them is absent or not positive.</summary>
  private static (int Width, int Height, int Columns, int Rows)? Header(JsonElement el) =>
      Positive(el, "width") is { } width && Positive(el, "height") is { } height
      && Positive(el, "columns") is { } columns && Positive(el, "rows") is { } rows
          ? (width, height, columns, rows)
          : null;

  private static int? Positive(JsonElement el, string name) =>
      Wire.Int(el, name) is { } value && value > 0 ? value : null;

  /// <summary>The decoded colours, or null when the payload is not base64 or does not carry
  ///     one RGB triple per cell.</summary>
  private static byte[]? Colours(string? data, int cells)
  {
    if (data is null)
    {
      return null;
    }

    try
    {
      byte[] rgb = Convert.FromBase64String(data);
      return rgb.Length == cells * 3 ? rgb : null;
    }
    catch (FormatException)
    {
      return null;
    }
  }
}

/// <summary>What two raster samples showed: how many cells changed beyond tolerance out of
///     how many, and whether the grid itself changed shape because the window was resized.
///     </summary>
public sealed record RasterChange(int ChangedSamples, int TotalSamples, bool Resized)
{
  /// <summary>The share of sampled cells that changed, 0..1.</summary>
  public double Fraction => TotalSamples == 0 ? 0 : (double)ChangedSamples / TotalSamples;
}

/// <summary>The raster gate's comparison: two samples of one window are the same picture
///     while no more than a small share of their cells differ beyond a per-channel
///     tolerance. Pure, so the decision is tested without a window.</summary>
public static class RasterDiff
{
  /// <summary>The per-channel difference a cell may carry and still read as the same colour.
  ///     </summary>
  public const int DefaultTolerance = 24;

  /// <summary>The share of cells that must change before the picture reads as changed.</summary>
  public const double DefaultChangedFraction = 0.005;

  /// <summary>Compares the previous sample with the current one: null when the picture is
  ///     unchanged, otherwise what changed. A null previous sample is the baseline.</summary>
  public static RasterChange? Compare(RasterSample? previous, RasterSample current,
      int tolerance = DefaultTolerance, double minFraction = DefaultChangedFraction)
  {
    ArgumentNullException.ThrowIfNull(current);
    if (previous is null)
    {
      return null;
    }

    if (previous.Columns != current.Columns || previous.Rows != current.Rows)
    {
      return new RasterChange(current.Count, current.Count, Resized: true);
    }

    int changed = ChangedCells(previous.Rgb, current.Rgb, tolerance);
    return changed >= Threshold(current.Count, minFraction)
        ? new RasterChange(changed, current.Count, Resized: false)
        : null;
  }

  /// <summary>The number of cells whose colour differs beyond tolerance in any channel.
  ///     </summary>
  private static int ChangedCells(byte[] before, byte[] after, int tolerance)
  {
    int changed = 0;
    for (int cell = 0; cell < after.Length / 3; cell++)
    {
      if (Differs(before, after, cell * 3, tolerance))
      {
        changed++;
      }
    }

    return changed;
  }

  /// <summary>True when one cell's colour moved beyond tolerance in any channel.</summary>
  private static bool Differs(byte[] before, byte[] after, int offset, int tolerance) =>
      Math.Abs(before[offset] - after[offset]) > tolerance
      || Math.Abs(before[offset + 1] - after[offset + 1]) > tolerance
      || Math.Abs(before[offset + 2] - after[offset + 2]) > tolerance;

  /// <summary>How many changed cells a grid of this size needs before it reads as a change:
  ///     the share rounded up, and never fewer than one.</summary>
  private static int Threshold(int cells, double minFraction) =>
      Math.Max(1, (int)Math.Ceiling(cells * minFraction));
}
