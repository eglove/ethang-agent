using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL;

/// <summary>SQLite-backed workflow review persistence: one <c>workflow_reviews</c> row per review,
///     bound to the workspace given at construction.
///     <para>WORKSPACE ISOLATION IS BY OWNERSHIP, NOT BY A COLUMN. The table carries no
///     <c>workspace_id</c>: a review is a child of a workflow, and the workflow already carries
///     the workspace, so every statement joins through <c>workflows</c> and a review of another
///     workspace's workflow is invisible - a create on one fails <c>WorkflowNotFound</c> rather
///     than leaking. A duplicated column would be a second copy of one fact that could disagree
///     with the first.</para>
///     <para>EXPECTED FAILURES FLOW AS <see cref="DomainError"/>S through <see cref="Result{T}"/>;
///     nothing here throws for an expected failure.</para>
///     <para>APPEND-ONLY: no update, no delete. A review is a historical fact about a version,
///     and revising one would rewrite history rather than record it.</para></summary>
public sealed class SqliteWorkflowReviewStore(AppDatabase database, string workspaceId)
    : IWorkflowReviewStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
  private readonly string _workspaceId = WorkspaceIdentity.Require(workspaceId);

  public async Task<Result<WorkflowReview>> CreateAsync(WorkflowReview review,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(review);
    // The write-time gate: a record a caller assembled by hand is checked exactly as one built
    // through a factory is, and a refusal never reaches the database.
    Result<WorkflowReview> valid = review.Validate();
    if (!valid.IsSuccess)
    {
      return Result.Failure<WorkflowReview>(valid.Error);
    }

    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      if (!await WorkflowExistsAsync(connection, transaction, review.WorkflowId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowReview>(NotFound(review.WorkflowId));
      }

      using (SqliteCommand insert = connection.CreateCommand())
      {
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO workflow_reviews (workflow_id, workflow_version, verdict,
                reviewer_session_id, reviewer_model, requirement_coverage, testability,
                blast_radius, step_design, findings_json, notes, created_at)
            VALUES (@workflowId, @workflowVersion, @verdict, @session, @model, @coverage,
                @testability, @blast, @stepDesign, @findings, @notes, @created);
            """;
        Add(insert, "@workflowId", review.WorkflowId);
        Add(insert, "@workflowVersion", review.WorkflowVersion);
        Add(insert, "@verdict", WorkflowReviewVerdictCodec.Encode(review.Verdict));
        Add(insert, "@session", review.ReviewerSessionId);
        Add(insert, "@model", review.ReviewerModel);
        Add(insert, "@coverage", review.Scores.RequirementCoverage);
        Add(insert, "@testability", review.Scores.Testability);
        Add(insert, "@blast", review.Scores.BlastRadius);
        Add(insert, "@stepDesign", review.Scores.StepDesign);
        Add(insert, "@findings", SerializeFindings(review.Findings));
        Add(insert, "@notes", review.Notes);
        Add(insert, "@created", Format(review.CreatedAt));
        _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      }

      int id;
      using (SqliteCommand idCommand = connection.CreateCommand())
      {
        idCommand.Transaction = transaction;
        idCommand.CommandText = "SELECT last_insert_rowid();";
        id = Convert.ToInt32(await idCommand.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(valid.Value with { Id = id });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowReview>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkflowReview>>> ListForWorkflowAsync(int workflowId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      List<WorkflowReview> reviews = [];
      string? corrupt = await ReadReviewsAsync(connection, workflowId, reviews, ct).ConfigureAwait(false);
      return corrupt is null
          ? Result.Success<IReadOnlyList<WorkflowReview>>(reviews)
          : Result.Failure<IReadOnlyList<WorkflowReview>>(Corrupt(workflowId, corrupt));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowReview>>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowReview?>> LatestForWorkflowAsync(int workflowId,
      CancellationToken ct = default)
  {
    Result<IReadOnlyList<WorkflowReview>> listed = await ListForWorkflowAsync(workflowId, ct)
        .ConfigureAwait(false);
    return listed.IsSuccess
        ? Result.Success(LastOrNull(listed.Value))
        : Result.Failure<WorkflowReview?>(listed.Error);
  }

  /// <summary>The newest review in a creation-ordered list, or null when there is none.</summary>
  private static WorkflowReview? LastOrNull(IReadOnlyList<WorkflowReview> reviews) =>
      reviews.Count == 0 ? null : reviews[^1];

  /// <summary>Reads a workflow's reviews in creation order, appending to <paramref name="into"/>.
  ///     <para>A ROW THAT CANNOT BE MATERIALIZED IS REPORTED BY ITS REASON rather than silently
  ///     skipped: a review the caller cannot see is a verdict it would then guess about, and
  ///     guessing is what the record exists to end.</para></summary>
  private async Task<string?> ReadReviewsAsync(SqliteConnection connection, int workflowId,
      List<WorkflowReview> into, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    // The join is what enforces workspace isolation: a review is visible only through a
    // workflow this workspace owns, because the table carries no workspace column of its own.
    command.CommandText = """
        SELECT r.id, r.workflow_id, r.workflow_version, r.verdict, r.reviewer_session_id,
            r.reviewer_model, r.requirement_coverage, r.testability, r.blast_radius,
            r.step_design, r.findings_json, r.notes, r.created_at
        FROM workflow_reviews r
        JOIN workflows w ON w.id = r.workflow_id
        WHERE r.workflow_id = @workflowId AND w.workspace_id = @ws
        ORDER BY r.id;
        """;
    Add(command, "@workflowId", workflowId);
    Add(command, "@ws", _workspaceId);
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    while (await reader.ReadAsync(ct).ConfigureAwait(false))
    {
      if (!TryReadReview(reader, out WorkflowReview? review, out string? reason))
      {
        return reason;
      }

      into.Add(review);
    }

    return null;
  }

  private static bool TryReadReview(SqliteDataReader reader,
      [NotNullWhen(true)] out WorkflowReview? review, [NotNullWhen(false)] out string? reason)
  {
    int id = reader.GetInt32(0);
    Result<WorkflowReviewVerdict> decoded = WorkflowReviewVerdictCodec.Decode(reader.GetString(3));
    if (!decoded.IsSuccess)
    {
      review = null;
      reason = $"review #{id}: {decoded.Error.Message}";
      return false;
    }

    if (!TryReadFindings(reader.GetString(10), out List<WorkflowReviewFinding>? findings,
        out string? findingReason))
    {
      review = null;
      reason = $"review #{id}: {findingReason}";
      return false;
    }

    review = new WorkflowReview(
        id,
        reader.GetInt32(1),
        reader.GetInt32(2),
        decoded.Value,
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        new WorkflowReviewScores(reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8),
            reader.GetInt32(9)),
        findings,
        reader.IsDBNull(11) ? null : reader.GetString(11),
        ParseTimestamp(reader.GetString(12)));
    reason = null;
    return true;
  }

  /// <summary>Reads the findings array. A payload that is not a JSON array of finding objects is
  ///     a NAMED reason, never an empty list: an unreadable findings array is exactly the case
  ///     where a fix session would be told 'the reviewer denied' with no notes.</summary>
  private static bool TryReadFindings(string payload,
      [NotNullWhen(true)] out List<WorkflowReviewFinding>? findings,
      [NotNullWhen(false)] out string? reason)
  {
    findings = null;
    try
    {
      List<WorkflowReviewFinding>? parsed = JsonSerializer.Deserialize<List<WorkflowReviewFinding>>(payload);
      if (parsed is null)
      {
        reason = "the findings payload deserialized to null.";
        return false;
      }

      findings = parsed;
      reason = null;
      return true;
    }
    catch (JsonException ex)
    {
      reason = $"the findings payload is not readable JSON: {ex.Message}";
      return false;
    }
  }

  private static string SerializeFindings(IReadOnlyList<WorkflowReviewFinding> findings) =>
      JsonSerializer.Serialize(findings);

  private async Task<bool> WorkflowExistsAsync(SqliteConnection connection,
      SqliteTransaction transaction, int workflowId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "SELECT 1 FROM workflows WHERE id=@id AND workspace_id=@ws;";
    Add(command, "@id", workflowId);
    Add(command, "@ws", _workspaceId);
    return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
  }

  private static DateTimeOffset ParseTimestamp(string value) =>
      DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

  private static string Format(DateTimeOffset value) =>
      value.ToString("o", CultureInfo.InvariantCulture);

  private static DomainError NotFound(int workflowId) => new("WorkflowNotFound",
      $"workflow #{workflowId} was not found in this workspace, so it cannot be reviewed.");

  private static DomainError Corrupt(int workflowId, string reason) => new("CorruptReviewRow",
      $"a review of workflow #{workflowId} could not be read: {reason}");

  private static DomainError Unavailable(SqliteException ex) => new("StorageUnavailable",
      $"the workflow review store could not complete the operation: {ex.Message}");

  private static void Add(SqliteCommand command, string name, object? value) =>
      command.Parameters.AddWithValue(name, value ?? DBNull.Value);
}
