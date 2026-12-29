using System.Text.RegularExpressions;

namespace eThangAgent.SkillDomain;

/// <summary>One capability provider as a skill reference is checked against: its id and the
///     action names it exposes.</summary>
/// <param name="Id">The provider id, which is the prefix a dotted reference is addressed by.
///     </param>
/// <param name="Actions">Every action name the provider exposes.</param>
public sealed record SkillToolProvider(string Id, IReadOnlyList<string> Actions);

/// <summary>The live capability surface, in the shape a skill reference is checked against.
///     <para>THIS IS A PROJECTION, NOT THE REGISTRY, and that is deliberate: the Skill Domain
///     references no Capability Domain, so the composition root projects the live registry into
///     this shape. What must never be a copy is the surface itself - it is rebuilt from the live
///     providers on every run, so a retired action cannot hide behind a stale list.</para>
///     <para>ACTION NAMES ARE GLOBALLY UNIQUE across providers, which is what makes a
///     <c>Tools.&lt;name&gt;</c> dispatch answerable from the surface alone.</para></summary>
/// <param name="Providers">Every registered provider.</param>
public sealed record SkillToolSurface(IReadOnlyList<SkillToolProvider> Providers)
{
  /// <summary>A surface with no providers: every reference is prose.</summary>
  public static SkillToolSurface Empty { get; } = new([]);

  /// <summary>True when a provider with this id is registered.</summary>
  /// <param name="id">The provider id.</param>
  public bool HasProvider(string id) =>
      Providers.Any(provider => string.Equals(provider.Id, id, StringComparison.Ordinal));

  /// <summary>The action names one provider exposes, or none when no such provider exists.
  ///     </summary>
  /// <param name="id">The provider id.</param>
  public IReadOnlyList<string> ActionsOf(string id) =>
      Providers.FirstOrDefault(provider => string.Equals(provider.Id, id, StringComparison.Ordinal))
          ?.Actions ?? [];

  /// <summary>True when the provider exposes this action.</summary>
  /// <param name="provider">The provider id.</param>
  /// <param name="action">The action name.</param>
  public bool HasAction(string provider, string action) =>
      ActionsOf(provider).Contains(action, StringComparer.Ordinal);

  /// <summary>True when any provider exposes this action. Action names are globally unique, so
  ///     this is what a <c>Tools.&lt;name&gt;</c> dispatch is checked against.</summary>
  /// <param name="action">The action name.</param>
  public bool HasActionAnywhere(string action) =>
      Providers.Any(provider => provider.Actions.Contains(action, StringComparer.Ordinal));

  /// <summary>Every provider id, in the order the surface carries them.</summary>
  public IReadOnlyList<string> ProviderIds() => [.. Providers.Select(provider => provider.Id)];

  /// <summary>How many dotted references in <paramref name="text"/> point into a provider the
  ///     surface has: the population a guard over this text is responsible for.
  ///     <para>IT COUNTS WITHOUT JUDGING, which is what makes it usable as a non-vacuity check.
  ///     A guard that examined nothing passes no matter what the text says, so the count is how
  ///     a caller proves the scan had something to look at.</para></summary>
  /// <param name="text">The text to count references in.</param>
  public int ReferenceCount(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    int count = 0;
    foreach (string provider in ProviderIds())
    {
      count += Regex.Count(text, Regex.Escape(provider) + @"\.[a-z][a-z0-9\-]*");
    }

    return count;
  }
}

/// <summary>One skill's reference to a capability action that does not resolve on the live
///     surface, or to a dispatch form the harness does not have.
///     <para><see cref="Reference"/> is the text AS WRITTEN (e.g. <c>agent.spawn</c>), so a
///     failure names what to fix rather than a byte offset.</para>
///     <para><see cref="Suggestion"/> is the nearest name the live surface does have, so the
///     failure carries the fix rather than only the fault.</para></summary>
/// <param name="Skill">The skill the reference was found in.</param>
/// <param name="Line">The 1-based line it sits on.</param>
/// <param name="Reference">The reference as written.</param>
/// <param name="Reason">Why it does not resolve, in the words a reader can act on.</param>
public sealed record SkillToolReferenceFinding(string Skill, int Line, string Reference, string Reason)
{
  /// <summary>The nearest existing name, or null when nothing on the surface is close enough to
  ///     be the fix. A suggestion is a hint, never a replacement: the reference is still wrong.
  ///     </summary>
  public string? Suggestion { get; init; }
}

/// <summary>The mechanical guard issue #308 asks for: no embedded skill may name a tool the
///     harness does not have.
///     <para>WHY A MECHANICAL GUARD AND NOT CAREFUL WRITING: a skill is the model's map of the
///     machinery. A stale map is worse than no map, because the model acts on it confidently -
///     it calls the documented action, gets an error, and spends iterations rediscovering a
///     surface that moved. Every previous rewrite of these skills was done by hand and drifted
///     again; a test that reads the LIVE registry cannot drift, because it has no copy of the
///     list to fall out of date.</para>
///     <para>TWO REFERENCE FORMS, because the skills use both. A dotted name
///     (<c>workflow.start</c>) is an action reference and must resolve. A
///     <c>Tools.&lt;name&gt;</c> form is a dispatch and must be a real action - except the two
///     documented meta-methods <c>Tools.List</c>, <c>Tools.Search</c> and <c>Tools.Describe</c>,
///     which are script locals the exec engine exposes to enumerate and search the surface, not
///     actions on it, plus <c>Tools.Require</c>, the local throw-on-error helper.</para>
///     <para>A DOTTED NAME WHOSE PROVIDER IS UNKNOWN IS NOT A VIOLATION. The corpus is full of
///     ordinary prose that looks like a reference - <c>package.json</c>, <c>agentskills.io</c>,
///     <c>input.messages</c>, a <c>*.md</c> file name - and a guard that flagged those would be
///     turned off within a day. Only a reference into a provider the harness actually has, or
///     into one it has RETIRED, is unambiguous enough to fail.</para>
///     <para>PURE: text in, findings out. No catalog, no registry, no I/O - so the same corpus
///     always yields the same answer and the composition test can drive it over the real
///     embedded resources against the real registry.</para></summary>
public static partial class SkillToolReferenceScanner
{
  /// <summary>The exec script locals that are NOT capability actions: <c>List</c>,
  ///     <c>Search</c> and <c>Describe</c> enumerate and search the surface, <c>Require</c>
  ///     wraps a call and throws on an error result, and <c>Invoke</c> is the generic dispatch
  ///     whose own argument names the action (the first form <see cref="Dispatch"/> matches, so
  ///     a quoted name is checked instead). Named explicitly because they are the only
  ///     documented exceptions; anything else in <c>Tools.*</c> form must be a real
  ///     action.</summary>
  public static readonly IReadOnlyList<string> ScriptLocals = ["List", "Describe", "Invoke", "Search", "Require"];

  /// <summary>Provider prefixes the harness has RETIRED. A reference into one is always a
  ///     violation, because the provider cannot come back: the whole surface is gone.
  ///     <para>THIS LIST EXISTS BECAUSE THE LIVE REGISTRY CANNOT CATCH A RETIRED PROVIDER. The
  ///     scanner only checks a reference whose first segment names a provider we still have,
  ///     which is what keeps ordinary prose like <c>package.json</c> out of the findings. That
  ///     rule silently passes a skill naming a provider that was deleted outright - the one case
  ///     where the reference is unambiguously stale and the registry has nothing left to compare
  ///     against.</para>
  ///     <para>A PROVIDER DELETION ADDS ITS PREFIX HERE IN THE SAME CHANGE, or every skill that
  ///     still names it passes silently.</para></summary>
  public static readonly IReadOnlyList<string> RetiredProviders = ["plan"];

  /// <summary>The longest edit distance still treated as a misspelling of a real name. Beyond
  ///     it the suggestion would be noise: a name three edits from every action is a different
  ///     name, not a typo.</summary>
  private const int NearestNameBudget = 2;

  /// <summary>A dotted action reference: <c>provider.action</c>, bounded so it does not
  ///     swallow a longer identifier, a file extension, or a URL.
  ///     <para>THE ACTION SEGMENT ADMITS UNDERSCORES because action names carry them -
  ///     <c>edit-document</c> and <c>skill_view</c> are both real, and a pattern that admitted
  ///     only hyphens would silently skip every reference to the second kind.</para></summary>
  [GeneratedRegex("(?<![A-Za-z0-9_.\\-])([a-z][a-z0-9\\-]*)\\.([a-z][a-z0-9_\\-]*)(?![A-Za-z0-9_\\-])")]
  private static partial Regex Dotted();

  /// <summary>A <c>Tools.&lt;name&gt;</c> dispatch, in both spellings the skills use: the
  ///     method form <c>Tools.read(</c> and the generic form
  ///     <c>Tools.Invoke("read", ...)</c>.
  ///     <para>The GENERIC form is matched FIRST on purpose: <c>Tools.Invoke("read", ...)</c>
  ///     also matches the method-form alternative (with <c>Invoke</c> as the name), and a
  ///     scanner that reported <c>Tools.Invoke</c> as a missing action would fail every skill
  ///     that uses the documented generic dispatch. Alternation is ordered, so the specific
  ///     spelling wins.</para></summary>
  [GeneratedRegex("Tools\\.Invoke\\(\\s*\"([A-Za-z_][A-Za-z0-9_]*)\"|Tools\\.([A-Za-z_][A-Za-z0-9_]*)\\s*\\(")]
  private static partial Regex Dispatch();

  /// <summary>Scans one skill body.</summary>
  /// <param name="skill">The skill name, used only to label findings.</param>
  /// <param name="body">The skill text.</param>
  /// <param name="surface">The live capability surface the references are checked against.
  ///     </param>
  public static IReadOnlyList<SkillToolReferenceFinding> Scan(string skill, string body,
      SkillToolSurface surface)
  {
    ArgumentNullException.ThrowIfNull(skill);
    ArgumentNullException.ThrowIfNull(body);
    ArgumentNullException.ThrowIfNull(surface);

    List<SkillToolReferenceFinding> findings = [];
    ScanDotted(skill, body, surface, findings);
    ScanRetired(skill, body, surface, findings);
    ScanDispatch(skill, body, surface, findings);
    return findings;
  }

  private static void ScanDotted(string skill, string body, SkillToolSurface surface,
      List<SkillToolReferenceFinding> findings)
  {
    foreach (Match match in Dotted().Matches(body))
    {
      string provider = match.Groups[1].Value;
      string action = match.Groups[2].Value;
      if (!surface.HasProvider(provider) || surface.HasAction(provider, action))
      {
        continue;
      }

      string? nearest = Nearest(action, surface.ActionsOf(provider));
      findings.Add(new SkillToolReferenceFinding(skill, LineOf(body, match.Index),
          $"{provider}.{action}",
          $"'{provider}' has no action '{action}'." + Hint(nearest is null ? null : $"{provider}.{nearest}"))
      {
        Suggestion = nearest is null ? null : $"{provider}.{nearest}",
      });
    }
  }

  /// <summary>Reports every reference into a provider the harness has retired, whatever the
  ///     action. The action name is not checked because there is nothing left to check it
  ///     against: the provider is gone, so every one of its actions is gone with it.
  ///     <para>THE SUGGESTION CROSSES PROVIDERS, because a retirement moves the work rather
  ///     than deleting it. An action name that survives on exactly one live provider is the
  ///     replacement a reader is looking for, and it is read off the surface rather than
  ///     remembered.</para></summary>
  private static void ScanRetired(string skill, string body, SkillToolSurface surface,
      List<SkillToolReferenceFinding> findings)
  {
    foreach (Match match in Dotted().Matches(body))
    {
      string provider = match.Groups[1].Value;
      string action = match.Groups[2].Value;
      if (!RetiredProviders.Contains(provider, StringComparer.Ordinal))
      {
        continue;
      }

      string? replacement = Replacement(provider, action, surface);
      findings.Add(new SkillToolReferenceFinding(skill, LineOf(body, match.Index),
          $"{provider}.{action}",
          $"'{provider}' is a retired provider; its actions no longer exist." + Hint(replacement))
      {
        Suggestion = replacement,
      });
    }
  }

  private static void ScanDispatch(string skill, string body, SkillToolSurface surface,
      List<SkillToolReferenceFinding> findings)
  {
    foreach (Match match in Dispatch().Matches(body))
    {
      // Group 1 is the quoted name inside Tools.Invoke (matched first); group 2 is the
      // method form. Exactly one of them participates in any given match.
      string name = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
      if (ScriptLocals.Contains(name, StringComparer.Ordinal) || surface.HasActionAnywhere(name))
      {
        continue;
      }

      string? nearest = Nearest(name, [.. surface.Providers.SelectMany(provider => provider.Actions)]);
      findings.Add(new SkillToolReferenceFinding(skill, LineOf(body, match.Index),
          $"Tools.{name}",
          $"no capability action '{name}' exists." + Hint(nearest))
      {
        Suggestion = nearest,
      });
    }
  }

  /// <summary>The live name that replaced a retired one: the action of the same name when a
  ///     live provider still exposes it, and otherwise the provider whose id is closest to the
  ///     retired one.</summary>
  /// <param name="provider">The retired provider id.</param>
  /// <param name="action">The action the reference named.</param>
  /// <param name="surface">The live surface.</param>
  private static string? Replacement(string provider, string action, SkillToolSurface surface)
  {
    string? carrier = surface.ProviderIds()
        .OrderBy(id => id, StringComparer.Ordinal)
        .FirstOrDefault(candidate => surface.HasAction(candidate, action));
    if (carrier is not null)
    {
      return $"{carrier}.{action}";
    }

    string? nearestProvider = Nearest(provider, surface.ProviderIds());
    return nearestProvider is null ? null : $"{nearestProvider}.{action}";
  }

  /// <summary>The candidate closest to <paramref name="wanted"/> within
  ///     <see cref="NearestNameBudget"/> edits, or null when none is that close.
  ///     <para>THE BUDGET IS WHAT KEEPS A SUGGESTION HONEST. Every name is within some distance
  ///     of every other, so an unbounded nearest name would confidently propose a replacement
  ///     for a reference that names something else entirely.</para>
  ///     <para>TIES RESOLVE ORDINALLY, so the same corpus always yields the same suggestion.
  ///     </para></summary>
  /// <param name="wanted">The name that did not resolve.</param>
  /// <param name="candidates">The names that do.</param>
  private static string? Nearest(string wanted, IReadOnlyList<string> candidates)
  {
    string? best = null;
    int bestDistance = int.MaxValue;
    foreach (string candidate in candidates.OrderBy(c => c, StringComparer.Ordinal))
    {
      int distance = Distance(wanted, candidate);
      if (distance < bestDistance)
      {
        bestDistance = distance;
        best = candidate;
      }
    }

    return bestDistance <= NearestNameBudget ? best : null;
  }

  /// <summary>The Levenshtein distance between two names: the fewest single-character
  ///     insertions, deletions or substitutions that turn one into the other.</summary>
  /// <param name="left">The first name.</param>
  /// <param name="right">The second name.</param>
  private static int Distance(string left, string right)
  {
    int[] previous = new int[right.Length + 1];
    int[] current = new int[right.Length + 1];
    for (int j = 0; j <= right.Length; j++)
    {
      previous[j] = j;
    }

    for (int i = 1; i <= left.Length; i++)
    {
      current[0] = i;
      for (int j = 1; j <= right.Length; j++)
      {
        int substitute = previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1);
        current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), substitute);
      }

      (previous, current) = (current, previous);
    }

    return previous[right.Length];
  }

  /// <summary>The sentence a finding ends with: the nearest name when there is one, and the
  ///     live surface when there is not.</summary>
  /// <param name="suggestion">The nearest existing name, or null.</param>
  private static string Hint(string? suggestion) => suggestion is null
      ? " Run Tools.List() for the live surface."
      : $" The nearest existing name is '{suggestion}'. Run Tools.List() for the live surface.";

  /// <summary>The 1-based line a byte offset falls on, so a finding points at a place a
  ///     reader can open.</summary>
  private static int LineOf(string body, int index)
  {
    int line = 1;
    for (int i = 0; i < index && i < body.Length; i++)
    {
      if (body[i] == '\n')
      {
        line++;
      }
    }

    return line;
  }
}
