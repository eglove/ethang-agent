namespace eThangAgent.ComputerUse.Host;

/// <summary>One pointer event that reached a delivery hook: its kind, the SCREEN point it
///     landed on, and the button or direction it carried. A drag carries both endpoints as
///     one event, because the two clicks of a drag are not two separate acts.</summary>
/// <param name="Kind">click, drag, or scroll.</param>
/// <param name="X">The screen x the event landed on.</param>
/// <param name="Y">The screen y the event landed on.</param>
/// <param name="ToX">A drag's end x; null for every other kind.</param>
/// <param name="ToY">A drag's end y; null for every other kind.</param>
/// <param name="Button">The mouse button a click or drag used.</param>
/// <param name="Direction">The direction a scroll carried.</param>
/// <param name="StateId">The observation this event was decided against, stamped by the
///     trail rather than supplied by the caller.</param>
public sealed record PointerEventRecord(
    string Kind,
    int X,
    int Y,
    int? ToX = null,
    int? ToY = null,
    string? Button = null,
    string? Direction = null,
    string? StateId = null)
{
  /// <summary>Every point this event marks, in the order the observation's `at` line names
  ///     them: one point for a click or a scroll, both endpoints for a drag.</summary>
  public IReadOnlyList<(int X, int Y)> Points => ToX is { } tx && ToY is { } ty
    ? [(X, Y), (tx, ty)]
    : [(X, Y)];
}

/// <summary>The pointer trail an observation reports: the cursor's screen position and the
///     events dispatched since the previous observation, newest last. Reading the trail
///     CLEARS it, so the numbers on a delivered overlay always correspond to the `at` lines
///     in the same result and a stale marker can never point at a control that has moved.
///     </summary>
public sealed class PointerTrail(Func<(int X, int Y)?> readCursor)
{
  /// <summary>How many events one observation reports at most.</summary>
  public const int MaxEvents = 10;

  private readonly Lock _gate = new();
  private readonly Func<(int X, int Y)?> _readCursor = readCursor;
  private readonly List<PointerEventRecord> _events = [];
  private string? _stateId;

  /// <summary>The state id the latest observation reported: what an event dispatched from
  ///     here on happened AT. Null before the first observation.</summary>
  public string? CurrentStateId
  {
    get
    {
      lock (_gate)
      {
        return _stateId;
      }
    }
  }

  /// <summary>Records the state id the latest observation reported, so every event
  ///     dispatched afterwards names the observation it was decided against.</summary>
  /// <param name="stateId">The observation's state id.</param>
  public void NoteState(string stateId)
  {
    lock (_gate)
    {
      _stateId = stateId;
    }
  }

  /// <summary>Records one dispatched pointer event, stamped with the state id the latest
  ///     observation reported. The oldest event is dropped once the trail holds
  ///     <see cref="MaxEvents"/>.</summary>
  /// <param name="pointerEvent">The event, with its resolved screen point.</param>
  public void Record(PointerEventRecord pointerEvent)
  {
    ArgumentNullException.ThrowIfNull(pointerEvent);
    lock (_gate)
    {
      _events.Add(pointerEvent with { StateId = _stateId });
      if (_events.Count > MaxEvents)
      {
        _events.RemoveAt(0);
      }
    }
  }

  /// <summary>Reads the cursor and drains the trail: the events since the previous
  ///     observation, newest last.</summary>
  public (int? CursorX, int? CursorY, IReadOnlyList<PointerEventRecord> Events) Drain()
  {
    (int X, int Y)? cursor = ReadCursor();
    List<PointerEventRecord> events;
    lock (_gate)
    {
      events = [.. _events];
      _events.Clear();
    }

    return (cursor?.X, cursor?.Y, events);
  }

  private (int X, int Y)? ReadCursor()
  {
    try
    {
      return _readCursor();
    }
#pragma warning disable CA1031 // Named decision: a cursor read that fails is an expected case; the observation states the cursor is unavailable rather than failing the capture.
    catch (Exception)
    {
      return null;
    }
#pragma warning restore CA1031
  }
}
