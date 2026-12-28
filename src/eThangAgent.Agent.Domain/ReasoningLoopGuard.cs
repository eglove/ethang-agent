namespace eThangAgent.AgentDomain;

/// <summary>Detects a model repeating its own reasoning: a substantial block of reasoning text
///     that recurs several times inside the recent window. Pure policy — it observes streamed
///     fragments and latches when the accumulated text is looping; the caller decides what the
///     trip means.</summary>
public sealed class ReasoningLoopGuard
{
  /// <summary>Length of the passage compared between occurrences.</summary>
  public const int BlockLength = 160;

  /// <summary>Occurrences of one block, the newest included, that trip the guard.</summary>
  public const int MinOccurrences = 3;

  /// <summary>Reasoning length below which the guard stays silent: too little text to loop.</summary>
  public const int MinTotalLength = 2_000;

  /// <summary>How much recent reasoning the guard keeps for comparison.</summary>
  public const int WindowLength = 32_768;

  /// <summary>New reasoning characters between checks: a check runs at most once per stride.</summary>
  public const int CheckStride = 80;

  private readonly char[] _window = new char[WindowLength];
  private readonly char[] _linear = new char[WindowLength];
  private int _start;
  private int _count;
  private int _sinceCheck;

  /// <summary>True once the guard has tripped; stays true until <see cref="Reset"/>.</summary>
  public bool IsTripped { get; private set; }

  /// <summary>Clears the accumulated text and the trip (one provider attempt).</summary>
  public void Reset()
  {
    _start = 0;
    _count = 0;
    _sinceCheck = 0;
    IsTripped = false;
  }

  /// <summary>Feeds one reasoning fragment. Returns true when the accumulated reasoning is
  ///     looping; the answer latches until <see cref="Reset"/>.</summary>
  /// <param name="fragment">The reasoning text the provider streamed.</param>
  public bool Observe(string fragment)
  {
    ArgumentNullException.ThrowIfNull(fragment);
    if (IsTripped)
    {
      return true;
    }

    if (fragment.Length == 0)
    {
      return false;
    }

    Append(fragment);
    _sinceCheck += fragment.Length;
    if (_count < MinTotalLength || _sinceCheck < CheckStride)
    {
      return false;
    }

    _sinceCheck = 0;
    IsTripped = Repeats();
    return IsTripped;
  }

  /// <summary>Appends a fragment to the sliding window, keeping only the newest
  ///     <see cref="WindowLength"/> characters.</summary>
  private void Append(string fragment)
  {
    if (fragment.Length >= WindowLength)
    {
      fragment.AsSpan(fragment.Length - WindowLength).CopyTo(_window);
      _start = 0;
      _count = WindowLength;
      return;
    }

    for (int i = 0; i < fragment.Length; i++)
    {
      int write = (_start + _count) % WindowLength;
      _window[write] = fragment[i];
      if (_count < WindowLength)
      {
        _count++;
      }
      else
      {
        _start = (_start + 1) % WindowLength;
      }
    }
  }

  /// <summary>True when the newest <see cref="BlockLength"/> characters occur at least
  ///     <see cref="MinOccurrences"/> times in the window.</summary>
  private bool Repeats()
  {
    for (int i = 0; i < _count; i++)
    {
      _linear[i] = _window[(_start + i) % WindowLength];
    }

    ReadOnlySpan<char> window = _linear.AsSpan(0, _count);
    ReadOnlySpan<char> probe = window[^BlockLength..];
    ReadOnlySpan<char> earlier = window[..^BlockLength];
    int occurrences = 1;
    int index = 0;
    while (index <= earlier.Length - BlockLength)
    {
      int found = earlier[index..].IndexOf(probe, StringComparison.Ordinal);
      if (found < 0)
      {
        return false;
      }

      occurrences++;
      if (occurrences >= MinOccurrences)
      {
        return true;
      }

      index += found + 1;
    }

    return false;
  }
}
