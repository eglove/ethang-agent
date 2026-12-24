namespace eThangAgent.ComputerUse.ACL;

/// <summary>One recorded change between two samples of a window: what appeared and what
///     disappeared, the watcher's own monotonic state id, whether the change was transient
///     (an element that appeared and disappeared before the model looked), the narration
///     the change was given, or null when it has none, and the pixel difference a raster
///     sample showed, or null when the change was an element change.</summary>
public sealed record ChangeEntry(DateTimeOffset At, string StateId, int Sequence,
    IReadOnlyList<LedgerElementRef> Added, IReadOnlyList<LedgerElementRef> Removed, bool Transient,
    string? Narration = null, RasterChange? Raster = null)
{
  /// <summary>Why the narration produced no sentence, or null when it produced one or was not
  ///     asked.</summary>
  public string? NarrationProblem { get; init; }
}

/// <summary>The watcher's change gate and log for one window: a sample identical to the
///     previous one is discarded, a sample that differs yields one entry, and the log keeps
///     the most recent entries up to a fixed capacity.
///     <para>THE GATE IS SEPARATE FROM THE OBSERVATION LEDGER. The ledger's model-visible
///     baseline is what index validation is measured against; the watcher samples in the
///     background and must never move that baseline, so it keeps its own previous sample and
///     its own state ids.</para></summary>
public sealed class WindowChangeLog
{
  /// <summary>How many entries the log keeps by default.</summary>
  public const int DefaultCapacity = 50;

  private readonly int _capacity;
  private readonly List<ChangeEntry> _entries = [];
  private readonly HashSet<LedgerElementRef> _addedSinceModelLook = [];
  private List<LedgerElementRef>? _previous;
  private RasterSample? _previousRaster;
  private int _sequence;
  private int _lastLookSequence;

  /// <summary>Creates a log keeping at most <paramref name="capacity"/> entries.</summary>
  public WindowChangeLog(int capacity = DefaultCapacity)
  {
    if (capacity < 1)
    {
      throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "capacity must be >= 1.");
    }

    _capacity = capacity;
  }

  /// <summary>The recorded changes, oldest first.</summary>
  public IReadOnlyList<ChangeEntry> Snapshot() => [.. _entries];

  /// <summary>Feeds one sample to the gate. The first sample is the baseline and yields
  ///     nothing; a sample identical to the previous one yields nothing; a sample that
  ///     differs yields one entry naming what was added and removed.</summary>
  public ChangeEntry? Observe(IReadOnlyList<LedgerElementRef> elements, DateTimeOffset at)
  {
    ArgumentNullException.ThrowIfNull(elements);
    if (_previous is null)
    {
      _previous = [.. elements];
      return null;
    }

    List<LedgerElementRef> remaining = [.. _previous];
    List<LedgerElementRef> added = [];
    foreach (LedgerElementRef element in elements)
    {
      int match = remaining.IndexOf(element);
      if (match >= 0)
      {
        remaining.RemoveAt(match);
      }
      else
      {
        added.Add(element);
      }
    }

    _previous = [.. elements];
    if (added.Count == 0 && remaining.Count == 0)
    {
      return null;
    }

    bool transient = remaining.Any(_addedSinceModelLook.Contains);
    foreach (LedgerElementRef element in added)
    {
      _ = _addedSinceModelLook.Add(element);
    }

    foreach (LedgerElementRef element in remaining)
    {
      _ = _addedSinceModelLook.Remove(element);
    }

    return Record(at, added, remaining, transient, raster: null);
  }

  /// <summary>Feeds one raster sample to the gate: the first sample is the baseline and
  ///     yields nothing, a sample showing the same picture within tolerance yields nothing,
  ///     and a sample showing a different picture yields one entry with no element rows and
  ///     the pixel difference it showed.</summary>
  public ChangeEntry? ObserveRaster(RasterSample sample, DateTimeOffset at)
  {
    ArgumentNullException.ThrowIfNull(sample);
    RasterChange? change = RasterDiff.Compare(_previousRaster, sample);
    _previousRaster = sample;
    return change is null ? null : Record(at, [], [], transient: false, change);
  }

  /// <summary>Records one entry under the next sequence number, trims the log to its
  ///     capacity, and returns the entry.</summary>
  private ChangeEntry Record(DateTimeOffset at, List<LedgerElementRef> added,
      List<LedgerElementRef> removed, bool transient, RasterChange? raster)
  {
    int sequence = ++_sequence;
    ChangeEntry entry = new(at, "w-" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
        sequence, added, removed, transient, Raster: raster);
    _entries.Add(entry);
    while (_entries.Count > _capacity)
    {
      _entries.RemoveAt(0);
    }

    return entry;
  }

  /// <summary>Stores the narration for the change with <paramref name="sequence"/>: the
  ///     entry is replaced by a copy carrying the words. An unknown sequence, or words that
  ///     are blank, leave the log unchanged.</summary>
  public void AttachNarration(int sequence, string narration)
  {
    if (string.IsNullOrWhiteSpace(narration))
    {
      return;
    }

    int index = _entries.FindIndex(entry => entry.Sequence == sequence);
    if (index >= 0)
    {
      _entries[index] = _entries[index] with { Narration = narration };
    }
  }

  /// <summary>Stores why the narration of the change with <paramref name="sequence"/> produced
  ///     no sentence. An unknown sequence, or a blank reason, leave the log unchanged.</summary>
  public void AttachNarrationProblem(int sequence, string problem)
  {
    if (string.IsNullOrWhiteSpace(problem))
    {
      return;
    }

    int index = _entries.FindIndex(entry => entry.Sequence == sequence);
    if (index >= 0)
    {
      _entries[index] = _entries[index] with { NarrationProblem = problem };
    }
  }

  /// <summary>The changes recorded since the model last looked, oldest first.</summary>
  public IReadOnlyList<ChangeEntry> SinceLastLook() =>
      [.. _entries.Where(entry => entry.Sequence > _lastLookSequence)];

  /// <summary>Records that the model has looked at the window: an element added before
  ///     this point is no longer a candidate for a transient change, and the changes on
  ///     record are no longer 'since the last look'.</summary>
  public void MarkModelLook()
  {
    _addedSinceModelLook.Clear();
    _lastLookSequence = _sequence;
  }
}
