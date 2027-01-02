using System.Text;

namespace eThangAgent.AgentDomain;

/// <summary>Detects a model repeating its own reasoning: one sentence, or the opening words of one
///     sentence, coming round again in a stretch of reasoning that carries little else. Pure
///     policy — it observes streamed fragments and latches when the reasoning is looping; the caller
///     decides what the trip means.</summary>
public sealed class ReasoningLoopGuard
{
  /// <summary>Normalized length below which a sentence is not counted: short structural lines
  ///     such as "[Fact]" recur in any list of test cases and are not reasoning.</summary>
  public const int MinUnitLength = 20;

  /// <summary>Raw characters a sentence holds before its terminator closes the unit, so a run of
  ///     short sentences is measured as one.</summary>
  public const int MinSentenceLength = 40;

  /// <summary>Occurrences of one sentence, or of one sentence opening, the newest included, that
  ///     trip the guard.</summary>
  public const int MinOccurrences = 3;

  /// <summary>Reasoning length below which the guard stays silent: too little text to loop.</summary>
  public const int MinTotalLength = 2_000;

  /// <summary>Distance back from the newest character at which the first occurrence of the
  ///     repeated sentence may lie.</summary>
  public const int MaxRegionLength = 8_000;

  /// <summary>Highest share of distinct sentences in the region that still reads as a loop: a model
  ///     drafting tests repeats a line per test and keeps producing new ones.</summary>
  public const double MaxDistinctShare = 0.45;

  /// <summary>Words compared as the opening of a sentence, so a paraphrase of the same sentence
  ///     counts as repetition.</summary>
  public const int OpeningWords = 3;

  /// <summary>New reasoning characters between checks: a check runs at most once per stride.</summary>
  public const int CheckStride = 80;

  /// <summary>Characters of a repeated sentence quoted in <see cref="RepeatedText"/>.</summary>
  public const int ExcerptLength = 120;

  private readonly List<Unit> _units = [];
  private readonly StringBuilder _current = new();
  private int _currentRaw;
  private bool _afterTerminator;
  private int _total;
  private int _sinceCheck;

  /// <summary>True once the guard has tripped; stays true until <see cref="Reset"/>.</summary>
  public bool IsTripped { get; private set; }

  /// <summary>The sentence that recurred, as the model wrote it; null until a trip.</summary>
  public string? RepeatedText { get; private set; }

  /// <summary>Occurrences of the repeated sentence, or of its opening, inside the region; zero
  ///     until a trip.</summary>
  public int RepeatedCount { get; private set; }

  /// <summary>Clears the accumulated reasoning and the trip (one provider attempt).</summary>
  public void Reset()
  {
    _units.Clear();
    _ = _current.Clear();
    _currentRaw = 0;
    _afterTerminator = false;
    _total = 0;
    _sinceCheck = 0;
    IsTripped = false;
    RepeatedText = null;
    RepeatedCount = 0;
  }

  /// <summary>Feeds one reasoning fragment. Returns true when the reasoning is looping; the answer
  ///     latches until <see cref="Reset"/>.</summary>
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

    foreach (char c in fragment)
    {
      Consume(c);
    }

    _sinceCheck += fragment.Length;
    if (_total < MinTotalLength || _sinceCheck < CheckStride)
    {
      return false;
    }

    _sinceCheck = 0;
    if (Repeats())
    {
      IsTripped = true;
    }

    return IsTripped;
  }

  /// <summary>Takes one character into the sentence being accumulated and closes the unit at a
  ///     line or sentence boundary once the sentence is long enough to carry meaning.</summary>
  private void Consume(char c)
  {
    _total++;
    _ = _current.Append(c);
    _currentRaw++;
    if (c is '\n')
    {
      CloseUnit();
      return;
    }

    if (_afterTerminator && char.IsWhiteSpace(c) && _currentRaw >= MinSentenceLength)
    {
      CloseUnit();
      return;
    }

    _afterTerminator = c is '.' or '?' or '!' or '…';
  }

  /// <summary>Records the sentence just ended when it is long enough to count, and starts the next.
  ///     </summary>
  private void CloseUnit()
  {
    if (_current.Length > 0)
    {
      string raw = _current.ToString();
      string normalized = Normalize(raw);
      if (normalized.Length >= MinUnitLength)
      {
        _units.Add(new Unit(normalized, Opening(normalized), Excerpt(raw), _total));
      }
    }

    _ = _current.Clear();
    _currentRaw = 0;
    _afterTerminator = false;
  }

  /// <summary>True when one sentence, or one sentence opening, occurred at least
  ///     <see cref="MinOccurrences"/> times inside the region and the stretch since its first
  ///     occurrence carries few new sentences. Records the recurring sentence and its count.</summary>
  private bool Repeats()
  {
    while (_units.Count > 0 && _total - _units[0].End > MaxRegionLength)
    {
      _units.RemoveAt(0);
    }

    if (_units.Count < MinOccurrences)
    {
      return false;
    }

    (int Count, string Display)? strongest = null;
    foreach ((string key, bool byOpening, int count) in Candidates())
    {
      if (!ReadsAsLoop(key, byOpening, out string display))
      {
        continue;
      }

      if (strongest is null || count > strongest.Value.Count)
      {
        strongest = (count, display);
      }
    }

    if (strongest is not { } found)
    {
      return false;
    }

    RepeatedCount = found.Count;
    RepeatedText = found.Display;
    return true;
  }

  /// <summary>Every sentence and sentence opening in the region that occurred often enough to be a
  ///     loop candidate, with its count.</summary>
  private List<(string Key, bool ByOpening, int Count)> Candidates()
  {
    Dictionary<string, int> sentences = Count(_units, unit => unit.Normalized);
    Dictionary<string, int> openings = Count(_units, unit => unit.Lead);
    List<(string Key, bool ByOpening, int Count)> candidates = [];
    foreach ((string key, int count) in sentences)
    {
      if (count >= MinOccurrences)
      {
        candidates.Add((key, false, count));
      }
    }

    foreach ((string key, int count) in openings)
    {
      if (count >= MinOccurrences)
      {
        candidates.Add((key, true, count));
      }
    }

    return candidates;
  }

  private static Dictionary<string, int> Count(List<Unit> units, Func<Unit, string> key)
  {
    Dictionary<string, int> counts = [];
    foreach (Unit unit in units)
    {
      string value = key(unit);
      if (value.Length == 0)
      {
        continue;
      }

      counts[value] = counts.TryGetValue(value, out int seen) ? seen + 1 : 1;
    }

    return counts;
  }

  /// <summary>True when the stretch from the candidate's first occurrence to the newest sentence
  ///     holds at most <see cref="MaxDistinctShare"/> distinct sentences; false when the candidate
  ///     never occurs in the region.</summary>
  private bool ReadsAsLoop(string key, bool byOpening, out string display)
  {
    int first = -1;
    int last = -1;
    for (int i = 0; i < _units.Count; i++)
    {
      string value = byOpening ? _units[i].Lead : _units[i].Normalized;
      if (!string.Equals(value, key, StringComparison.Ordinal))
      {
        continue;
      }

      if (first < 0)
      {
        first = i;
      }

      last = i;
    }

    display = last < 0 ? string.Empty : _units[last].Display;
    if (first < 0)
    {
      return false;
    }

    HashSet<string> distinct = [];
    for (int i = first; i < _units.Count; i++)
    {
      _ = distinct.Add(_units[i].Normalized);
    }

    double share = (double)distinct.Count / (_units.Count - first);
    return share <= MaxDistinctShare;
  }

  /// <summary>Lower case letters and digits with single spaces between the words; every other
  ///     character is a word break.</summary>
  private static string Normalize(string raw)
  {
    StringBuilder builder = new(raw.Length);
    bool gap = false;
    foreach (char c in raw)
    {
      if (char.IsLetterOrDigit(c))
      {
        if (gap && builder.Length > 0)
        {
          _ = builder.Append(' ');
        }

        gap = false;
        _ = builder.Append(char.ToLowerInvariant(c));
      }
      else
      {
        gap = true;
      }
    }

    return builder.ToString();
  }

  /// <summary>The first <see cref="OpeningWords"/> words of a normalized sentence, or the whole
  ///     sentence when it holds no more than that.</summary>
  private static string Opening(string normalized)
  {
    string[] words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return words.Length <= OpeningWords ? normalized : string.Join(' ', words.Take(OpeningWords));
  }

  /// <summary>The sentence as the model wrote it, whitespace collapsed and capped at
  ///     <see cref="ExcerptLength"/> characters.</summary>
  private static string Excerpt(string raw)
  {
    string collapsed = string.Join(' ', raw.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    return collapsed.Length <= ExcerptLength ? collapsed : collapsed[..ExcerptLength] + "...";
  }

  /// <summary>One closed sentence: its normalized form, the opening compared for paraphrase, the
  ///     text shown to the model, and the position it ended at.</summary>
  private readonly record struct Unit(string Normalized, string Lead, string Display, int End);
}
