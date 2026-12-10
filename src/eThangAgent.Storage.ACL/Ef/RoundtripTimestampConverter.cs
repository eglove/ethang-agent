using System.Globalization;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace eThangAgent.Storage.ACL.Ef;

/// <summary>Stores a timestamp as the round-trip text this database has always written.
///     <para>EF's own SQLite mapping writes the same instant with a space where the round-trip
///     format puts a <c>T</c>. Reads tolerate both, but text comparison does not: every
///     ordering and range filter in this database compares these columns as text, so a single
///     row written in the other shape would sort into the wrong century. Converting explicitly
///     keeps one format for every row, old and new.</para></summary>
public sealed class RoundtripTimestampConverter : ValueConverter<DateTimeOffset, string>
{
  /// <summary>Round-trip on the way out, round-trip-kind parse on the way in.</summary>
  public RoundtripTimestampConverter()
      : base(
          value => value.ToString("o", CultureInfo.InvariantCulture),
          text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
  {
  }
}
