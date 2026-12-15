using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Read-only inspection seam over the agent's own app database — the store
///     behind sessions, transcripts, state, skills, and preferences.
///     Implementations must run every statement on a read-only connection so no input
///     can mutate the database. SQL passed to <see cref="QueryAsync"/> must already
///     have passed <see cref="ReadOnlySqlValidator.Validate"/>; the read-only
///     connection remains the enforcement backstop.</summary>
public interface ISelfDatabaseAccess
{
  /// <summary>Reports the database structure: schema version, every table and view
  ///     with its columns and indexes. Internal sqlite_* tables and FTS5 shadow
  ///     tables are hidden from the report; row counts appear only when
  ///     <paramref name="includeCounts"/> is true.</summary>
  Task<Result<SelfDatabaseSchema>> DescribeAsync(bool includeCounts, CancellationToken ct = default);

  /// <summary>Runs one read-only query and returns up to <paramref name="maxRows"/>
  ///     rows, reporting whether more existed beyond the cap. Any SQLite failure
  ///     (syntax, unknown object, readonly violation) surfaces as a
  ///     <c>QueryFailed</c> error the caller can show verbatim.</summary>
  Task<Result<SelfQueryResult>> QueryAsync(string sql, int maxRows, CancellationToken ct = default);

  /// <summary>Reads one page of a table or view: its columns and the rows at
  ///     <paramref name="offset"/> up to <paramref name="limit"/>, reporting whether more rows
  ///     exist beyond the page. The implementation quotes the identifier, so a name that needs
  ///     quoting is read as the object it names. A blank name, a limit below 1, or a negative
  ///     offset is refused with <see cref="ToolErrorCodes.InvalidParameterValue"/>.</summary>
  Task<Result<SelfQueryResult>> ReadTablePageAsync(string table, int limit, int offset,
      CancellationToken ct = default);
}
