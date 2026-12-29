using System.Globalization;
using System.Text;

namespace eThangAgent.CapabilityDomain;

/// <summary>One ranked search hit over the capability surface.</summary>
public sealed record CapabilitySearchMatch(
    string ProviderId,
    ActionDescriptor Action,
    int Score,
    bool AllTokensMatched);

/// <summary>Full-text search over the capability surface: the model finds a tool by what it
///     wants to do rather than by remembering the action name. Each query token is matched
///     case-insensitively against the action's name, its declared keywords, its summary, its
///     description, its parameter names and descriptions, and its provider id. Matches that
///     explain every query token rank above partial matches, then higher field weight, then
///     name order. Results are bounded by the caller's limit (1..50) and deterministic.
///     <para>An empty or token-free query is refused: <see cref="Find"/> throws
///     <see cref="ArgumentException"/> and <see cref="Render"/> returns an in-band
///     <c>Error [InvalidParameterValue]</c> line so a model-facing call never kills the
///     enclosing script.</para></summary>
public static class CapabilitySearch
{
  public const int DefaultLimit = 8;
  public const int MaxLimit = 50;

  public const string DescribeHint =
      "Call Tools.Describe(\"<name>\") for its parameters and contract.";

  public const string EmptyQueryError =
      "Error [InvalidParameterValue]: Tools.Search needs a word or phrase to search for.";

  public static IReadOnlyList<CapabilitySearchMatch> Find(
      ICapabilityRegistry registry, string query, int limit = DefaultLimit)
  {
    ArgumentNullException.ThrowIfNull(registry);
    List<string> tokens = SearchTokens(query);
    _ = Bounded(limit);
    string queryPhrase = string.Join(" ", tokens);
    List<CapabilitySearchMatch> matches = [];
    foreach (ProviderCapabilities provider in registry.Providers)
    {
      foreach (ActionDescriptor action in provider.Actions)
      {
        SearchableAction fields = new(provider.Id, action);
        int score = 0;
        bool all = true;
        foreach (string token in tokens)
        {
          int best = fields.BestWeight(token);
          if (best == 0)
          {
            all = false;
          }
          score += best;
        }

        score += fields.PhraseBonus(queryPhrase);
        if (score > 0)
        {
          matches.Add(new CapabilitySearchMatch(provider.Id, action, score, all));
        }
      }
    }

    return [.. matches
        .OrderByDescending(m => m.AllTokensMatched)
        .ThenByDescending(m => m.Score)
        .ThenBy(m => m.Action.Name, StringComparer.Ordinal)
        .Take(limit)];
  }

  public static string Render(ICapabilityRegistry registry, string query,
      int limit = DefaultLimit)
  {
    ArgumentNullException.ThrowIfNull(registry);
    if (query is null || Normalize(query).Length == 0)
    {
      return EmptyQueryError;
    }

    IReadOnlyList<CapabilitySearchMatch> matches = Find(registry, query, limit);
    if (matches.Count == 0)
    {
      return string.Format(CultureInfo.InvariantCulture,
          "No tool matches \"{0}\". Try fewer or different words; Tools.List() prints every action name.",
          query.Trim());
    }

    string lines = string.Join("\n",
        matches.Select(m => string.Concat(m.Action.Name, " — ", m.Action.Summary)));
    return lines + "\n\n" + DescribeHint;
  }

  private static List<string> SearchTokens(string query)
  {
    List<string> tokens = query is null ? [] : Tokens(query);
    return tokens.Count == 0
        ? throw new ArgumentException("Query must contain a searchable word.", nameof(query))
        : tokens;
  }

  private static int Bounded(int limit) =>
      limit is < 1 or > MaxLimit
          ? throw new ArgumentOutOfRangeException(nameof(limit), limit,
              $"Limit must be within 1..{MaxLimit.ToString(CultureInfo.InvariantCulture)}.")
          : limit;

  private static List<string> Tokens(string text) =>
      [.. Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

  private static string Normalize(string text)
  {
    if (string.IsNullOrWhiteSpace(text))
    {
      return string.Empty;
    }

    StringBuilder sb = new(text.Length);
    foreach (char c in text)
    {
      if (char.IsLetterOrDigit(c))
      {
        _ = sb.Append(char.ToLowerInvariant(c));
      }
      else if (sb.Length > 0 && sb[^1] != ' ')
      {
        _ = sb.Append(' ');
      }
    }

    return sb.ToString().TrimEnd();
  }

  /// <summary>The normalized searchable fields of one action; weights rank name over keyword
  ///     over summary over parameter over description.</summary>
  private sealed class SearchableAction(string providerId, ActionDescriptor action)
  {
    private const int NameTokenWeight = 100;
    private const int KeywordTokenWeight = 80;
    private const int NameSubstringWeight = 60;
    private const int KeywordSubstringWeight = 45;
    private const int SummaryWeight = 30;
    private const int ProviderWeight = 25;
    private const int ParameterNameWeight = 15;
    private const int DescriptionWeight = 10;
    private const int ParameterDescriptionWeight = 8;
    private const int NamePhraseBonus = 120;
    private const int KeywordPhraseBonus = 50;

    private readonly string _name = Normalize(action.Name);
    private readonly List<string> _nameTokens = Tokens(action.Name);
    private readonly string _summary = Normalize(action.Summary);
    private readonly string _description = Normalize(action.Description);
    private readonly string _provider = Normalize(providerId);
    private readonly List<string> _keywordTexts = [.. action.Keywords.Select(Normalize)];
    private readonly List<List<string>> _keywordTokens = [.. action.Keywords.Select(Tokens)];
    private readonly List<(string Name, string Description)> _parameters =
        [.. action.Parameters.Select(p => (Normalize(p.Name), Normalize(p.Description)))];

    public int BestWeight(string token)
    {
      int best = NameWeight(token);
      best = Math.Max(best, KeywordWeight(token));
      best = Math.Max(best, Match(_summary, SummaryWeight, token));
      best = Math.Max(best, Match(_provider, ProviderWeight, token));
      best = Math.Max(best, ParametersWeight(token));
      return Math.Max(best, Match(_description, DescriptionWeight, token));
    }

    public int PhraseBonus(string queryPhrase)
    {
      int bonus = string.Equals(string.Join(" ", _nameTokens), queryPhrase, StringComparison.Ordinal)
          ? NamePhraseBonus
          : 0;
      return _keywordTexts.Contains(queryPhrase, StringComparer.Ordinal)
          ? bonus + KeywordPhraseBonus
          : bonus;
    }

    private int NameWeight(string token) =>
        _nameTokens.Contains(token)
            ? NameTokenWeight
            : Match(_name, NameSubstringWeight, token);

    private int KeywordWeight(string token)
    {
      int best = 0;
      for (int i = 0; i < _keywordTexts.Count; i++)
      {
        if (_keywordTokens[i].Contains(token))
        {
          return KeywordTokenWeight;
        }

        best = Math.Max(best, Match(_keywordTexts[i], KeywordSubstringWeight, token));
      }

      return best;
    }

    private int ParametersWeight(string token)
    {
      int best = 0;
      foreach ((string name, string description) in _parameters)
      {
        best = Math.Max(best, Match(name, ParameterNameWeight, token));
        best = Math.Max(best, Match(description, ParameterDescriptionWeight, token));
      }

      return best;
    }

    private static int Match(string text, int weight, string token) =>
        text.Contains(token, StringComparison.Ordinal) ? weight : 0;
  }
}
