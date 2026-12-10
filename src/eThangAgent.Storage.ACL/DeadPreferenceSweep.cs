using System.Globalization;
using System.Text.Json.Nodes;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>One-time startup sweep for durable rows whose feature was deleted (issue #298,
///     extended to state rows by issue #310).
///     <para>Dead preferences and dead state keys are key-value strings with no schema, so they
///     cannot be removed by a migration the way a table can: the sweep deletes the rows whose
///     keys match a named prefix or namespace and reports what it removed. It runs on every app
///     start rather than once, because a delete leaves no marker to remember — the second run
///     simply finds nothing, which is the cheapest correct answer and needs no extra state.</para>
///     <para>PREFIXES ARE NAMED EXPLICITLY (D3): a pattern like <c>%selection%</c> would
///     eventually eat a live key. Every entry here is a key whose reader and writer are both
///     deleted, so nothing can recreate it.</para></summary>
public static class DeadPreferenceSweep
{
  /// <summary>Key PREFIXES whose feature is deleted. Every entry ends with its own
  ///     separator (<c>:</c>), so a prefix can never swallow a longer sibling key that merely
  ///     starts with the same text — <c>smart_selection_notes</c> survives <c>smart_selection:</c>
  ///     because the separator is part of the match. A key is added here only when the code
  ///     that read and wrote it is gone.
  ///     <para><c>smart_selection:</c> — the smart-selection feature's per-workspace constraints
  ///     (<c>smart_selection:{provider}:{workspaceRoot}</c>). The selector itself
  ///     (<c>IModelSelector</c>, <c>SmartModelSelector</c>, <c>MeasuredMixPolicy</c>) is deleted;
  ///     zero references remain in <c>src/</c>.</para></summary>
  public static IReadOnlyList<string> DeadKeyPrefixes { get; } = ["smart_selection:"];

  /// <summary>EXACT keys whose feature is deleted. An exact key cannot over-match by
  ///     construction, which is why the retired remote-host toggle is named here rather than
  ///     as a prefix: <c>subagent_remote_host</c> as a prefix would also eat a hypothetical
  ///     <c>subagent_remote_host_*</c> sibling, and the toggle's key has no suffix to anchor
  ///     on. Every conversation runs in its own child host unconditionally (spec D6/D7), so
  ///     the toggle and its key are deleted; zero references remain in <c>src/</c>.</summary>
  ///     <para>ISSUE #316 D3 CHECKED, AND THE SWEEP IS CORRECTLY UNCHANGED. D3 anticipated
  ///     that retiring <c>agent_links</c> would leave a preference-key cousin to sweep. It
  ///     does not: verified across the whole history (<c>git log --all -S agent_link_target</c>
  ///     returns nothing, and no <c>agent_link*</c> key appears in any stored row), the link
  ///     registry was persisted in the <c>agent_links</c> TABLE and never in a preference, so
  ///     V30's DROP is the whole cleanup. Naming a key here that never existed would make
  ///     this sweep claim a removal it cannot perform - the same class of lie as a dormant
  ///     table, which is what D2 exists to forbid.</para>
  public static IReadOnlyList<string> DeadKeys { get; } = ["subagent_remote_host"];

  /// <summary>STATE namespaces whose feature is deleted (issue #310). The todo list was the
  ///     only writer of the <c>todo</c> namespace - one whole-document key per workspace,
  ///     measured at 80,726 characters - and the tool, its document types, and its storage
  ///     adapter are gone, so nothing can recreate it. Reported as <c>state:todo/list</c>.
  ///     <para>A namespace rather than a key: the reservation that protected it is deleted
  ///     too, so a stale row is the only thing left and every row under it is dead by
  ///     construction.</para></summary>
  public static IReadOnlyList<string> DeadStateNamespaces { get; } = ["todo"];

  /// <summary>Deletes every preference row whose key starts with a dead prefix. Returns the
  ///     removed keys in ordinal order so the caller can log them; an empty result means there
  ///     was nothing to remove. A storage failure is reported as a Result failure rather than
  ///     thrown: a cleanup that cannot run must never stop the app from starting.</summary>
  public static async Task<Result<IReadOnlyList<string>>> SweepAsync(
      AppDatabase database, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(database);

    try
    {
#pragma warning disable CA2007
      await using AppDbContext context = database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      List<string> removed = [];
      // Prefixes match by PREFIX; exact keys match by EQUALITY, and LIKE's own wildcards are
      // escaped, so a prefix containing '%' or '_' matches literally - the whole point of naming
      // prefixes is that nothing unintended is eaten.
      foreach (string prefix in DeadKeyPrefixes)
      {
        string pattern = EscapeLike(prefix) + "%";
        removed.AddRange(await context.AppPreferences
            .AsNoTracking()
            .Where(row => EF.Functions.Like(row.Key, pattern, "\\"))
            .OrderBy(row => row.Key)
            .Select(row => row.Key)
            .ToListAsync(ct).ConfigureAwait(false));
      }

      foreach (string dead in DeadKeys)
      {
        string exact = dead;
        removed.AddRange(await context.AppPreferences
            .AsNoTracking()
            .Where(row => row.Key == exact)
            .OrderBy(row => row.Key)
            .Select(row => row.Key)
            .ToListAsync(ct).ConfigureAwait(false));
      }

      if (removed.Count > 0)
      {
        List<string> keys = [.. removed];
        _ = await context.AppPreferences
            .Where(row => keys.Contains(row.Key))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      }

      // MEMBER-LEVEL sweep for a payload whose CONTAINER survives (routing removal):
      // the row stays because it still carries live sections, so the dead member is
      // stripped from the JSON in place and the key is reported as '<key>#routing'.
      await StripDeadMembersAsync(context, removed, ct).ConfigureAwait(false);

      // STATE rows whose whole namespace is dead (issue #310): reported as
      // 'state:<ns>/<name>' so a workspace whose todos vanish is announced, never a
      // silent data loss.
      await SweepDeadStateNamespacesAsync(context, removed, ct).ConfigureAwait(false);

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success<IReadOnlyList<string>>(removed);
    }
    // Named decision (CA1031): the sweep is a startup cleanup, not a feature. A locked or
    // unreadable database must not stop the app from opening - it reports the failure.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031
    {
      return Result.Failure<IReadOnlyList<string>>(
          new DomainError("DeadPreferenceSweepFailed", ex.Message));
    }
  }

  /// <summary>The payload MEMBERS whose feature is deleted, keyed by the preference-key
  ///     prefix whose JSON carries them.
  ///     <para>THIS IS NOT A KEY DELETE: the container row SURVIVES because it still carries
  ///     live sections (server_tools, plugins, reasoning_summary), so a whole-key sweep would
  ///     destroy settings the user still wants. Only the named member is stripped.</para>
  ///     <para><c>provider_settings:*#routing</c> - OpenRouter provider routing was DELETED
  ///     (the user now picks one model/provider pair instead of configuring routing). A stored
  ///     payload still carrying <c>routing</c> is not merely dead weight: it was the OTHER
  ///     writer of the request's <c>provider</c> key, so leaving it would describe a request
  ///     the harness can no longer make.</para></summary>
  public static IReadOnlyDictionary<string, IReadOnlyList<string>> DeadMembersByKeyPrefix { get; } =
      new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
      {
        ["provider_settings:"] = ["routing"],
      };

  /// <summary>Strips every dead member from the JSON payload of each matching preference row,
  ///     reporting each strip as <c>&lt;key&gt;#&lt;member&gt;</c>. A row whose JSON is
  ///     unparseable, or whose payload is not an object, is LEFT ALONE and reported - corrupt
  ///     storage is an infrastructure fault, and a cleanup that rewrote it would destroy
  ///     evidence a human needs.</summary>
  private static async Task StripDeadMembersAsync(AppDbContext context,
      List<string> removed, CancellationToken ct)
  {
    foreach ((string prefix, IReadOnlyList<string> members) in DeadMembersByKeyPrefix)
    {
      string pattern = EscapeLike(prefix) + "%";
      List<PreferencePayload> rows = await context.AppPreferences
          .AsNoTracking()
          .Where(row => EF.Functions.Like(row.Key, pattern, "\\"))
          .OrderBy(row => row.Key)
          .Select(row => new PreferencePayload(row.Key, row.Value))
          .ToListAsync(ct).ConfigureAwait(false);

      foreach (PreferencePayload row in rows)
      {
        if (StripMembers(row.Value, members) is not { } stripped)
        {
          continue;
        }

        string key = row.Key;
        string json = stripped.Json;
        DateTimeOffset at = DateTimeOffset.UtcNow;
        _ = await context.AppPreferences
            .Where(candidate => candidate.Key == key)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(candidate => candidate.Value, json)
                    .SetProperty(candidate => candidate.UpdatedAt, at),
                ct).ConfigureAwait(false);
        removed.AddRange(stripped.RemovedMembers.Select(member => key + "#" + member));
      }
    }
  }

  /// <summary>One preference row's key and stored payload.</summary>
#pragma warning disable CA1812 // Avoid uninstantiated internal classes
  private sealed record PreferencePayload(string Key, string Value);
#pragma warning restore CA1812 // Avoid uninstantiated internal classes

  /// <summary>Deletes every <c>state_keys</c> row whose namespace is one of
  ///     <see cref="DeadStateNamespaces"/>, reporting each as <c>state:&lt;ns&gt;/&lt;name&gt;</c>.
  ///     <para>This is a STATE sweep, not a preference one: the todo document lived in the
  ///     State Domain's key-value table, so removing the tool without this would leave an
  ///     80 KB row that nothing can read and nothing can delete. The namespace match is an
  ///     EQUALITY test - a prefix test would eat a hypothetical <c>todos</c> namespace, and
  ///     the whole point of naming namespaces is that nothing unintended goes.</para></summary>
  private static async Task SweepDeadStateNamespacesAsync(AppDbContext context,
      List<string> removed, CancellationToken ct)
  {
    foreach (string ns in DeadStateNamespaces)
    {
      string dead = ns;
      List<string> names = await context.StateKeys
          .AsNoTracking()
          .Where(row => row.Ns == dead)
          .OrderBy(row => row.WorkspaceId)
          .ThenBy(row => row.Name)
          .Select(row => row.Name)
          .ToListAsync(ct).ConfigureAwait(false);
      if (names.Count == 0)
      {
        continue;
      }

      _ = await context.StateKeys
          .Where(row => row.Ns == dead)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      removed.AddRange(names.Select(name => "state:" + dead + "/" + name));
    }
  }

  /// <summary>Removes the named members from one JSON object payload. Returns null when
  ///     nothing was removed (so a clean row is never rewritten), or the stripped JSON plus
  ///     the member names actually removed. Unparseable JSON or a non-object payload returns
  ///     null and leaves the row untouched.</summary>
  private static (string Json, IReadOnlyList<string> RemovedMembers)? StripMembers(
      string json, IReadOnlyList<string> members)
  {
    JsonNode? node;
    try
    {
      node = JsonNode.Parse(json);
    }
    // Named decision (CA1031): a cleanup must not crash startup on corrupt storage; the
    // unparseable row is simply left as-is for a human to inspect.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
#pragma warning restore CA1031
    {
      return null;
    }

    if (node is not JsonObject payload)
    {
      return null;
    }

    // Remove() returns true only when the member existed, so it doubles as the filter:
    // the list ends up holding exactly the members this payload actually carried.
    List<string> removedMembers = [];
    foreach (string member in members.Where(payload.Remove))
    {
      removedMembers.Add(member);
    }

    return removedMembers.Count == 0 ? null : (payload.ToJsonString(), removedMembers);
  }

  /// <summary>The one-line log message for a completed sweep: silent when nothing was
  ///     removed (a startup line about nothing is noise), and otherwise names every key so
  ///     the removal is auditable after the fact.</summary>
  public static string? DescribeOutcome(IReadOnlyList<string> removed)
  {
    ArgumentNullException.ThrowIfNull(removed);
    return removed.Count == 0
        ? null
        : string.Format(CultureInfo.InvariantCulture,
            "dead feature sweep removed {0} row(s): {1}",
            removed.Count,
            string.Join(", ", removed));
  }

  /// <summary>Escapes LIKE's own wildcards so a named prefix matches literally.</summary>
  private static string EscapeLike(string value) => value
      .Replace("\\", "\\\\", StringComparison.Ordinal)
      .Replace("%", "\\%", StringComparison.Ordinal)
      .Replace("_", "\\_", StringComparison.Ordinal);
}
