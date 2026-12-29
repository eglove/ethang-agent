using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;


/// <summary>SQLite-backed persistence for spawned agents, their transcripts, and domain events.
///     Lives in the same app database as SqliteStateStore and follows its connection and
///     serialization discipline (System.Text.Json defaults, "o"-format timestamps).</summary>
// Named decision (CA1001): process-lifetime singleton owned by the composition root —
// disposing the write gate on teardown adds no value.
#pragma warning disable CA1001 // Types that own disposable fields should be disposable
public sealed class SqliteAgentStore(
    AppDatabase database,
    Func<string?, IImageStore?>? imagesFor = null) : IAgentStore, IAgentEventLog
{
  private const string SpawnedEventType = "spawned";
  private const string CompletedEventType = "completed";
  private const string ReasoningEventType = "reasoning";
  private const string UsageEventType = "usage";
  private const string TurnMeasuredEventType = "turn_measured";

  /// <summary>One persisted content part: the meta_json entry shape. Concrete by design -
  ///     System.Text.Json cannot deserialize the abstract MessagePart.
  ///     <para>Exactly one payload field is populated and the unpopulated one is absent from
  ///     the JSON: <see cref="Base64Data"/> for an inline image, <see cref="Path"/> for a
  ///     reference to a stored image. A row written before references existed carries
  ///     Base64Data alone and deserializes unchanged.</para>
  ///     <para>A THIRD SHAPE RECORDS A REMOVAL: <see cref="RemovedBytes"/> is what V43 left in place
  ///     of a payload it stripped from history, so a row that lost its picture still says how large
  ///     the picture was. It carries no payload and no path, and it rebuilds to NO part - the strip
  ///     is a one-way removal of bytes, not a new kind of image.</para></summary>
  internal sealed record MessageMetaPart(string MediaType,
      [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Base64Data = null,
      [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
      [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RemovedBytes = null);

  /// <summary>Message fields without a dedicated column, serialized into agent_messages.meta_json.
  ///     Parts (content parts such as tool-produced images) ride here as a nullable entry list;
  ///     rows written before parts existed carry no parts key and read back with Parts null.
  ///     <para>A NULL ENTRY records an image that did not land: the store could not produce a file
  ///     for it and deliberately kept no payload in the row, so the entry's only job is to hold the
  ///     position its part occupied. The message's own text is what says an image was there.</para>
  ///     </summary>
  internal sealed record MessageMeta(DateTimeOffset Timestamp, IReadOnlyList<ToolCall>? ToolCalls,
      string? ToolCallId, IReadOnlyList<MessageMetaPart?>? Parts = null,
      [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UserMessageId = null,
      [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasoningJson = null);

  /// <summary>Maps conversation parts onto the meta_json entry shape, persisting an image
  ///     payload as a FILE PLUS A POINTER.
  ///     <para>AN IMAGE WHOSE FILE THE SINK FAILED TO WRITE IS NOT STORED AS BYTES INSTEAD. A null
  ///     entry means exactly that: no reference names a file that was never written, and the
  ///     payload does not fall back into the row. The alternative - keeping a 20 MB screenshot
  ///     inline because its file could not be written - is the payload shape this store exists to
  ///     remove, and it would silently reappear on exactly the path that is already failing.</para>
  ///     <para>Part kinds with no entry representation are a programmer error (extend the mapping
  ///     with the kind), never a silent drop.</para>
  ///     <para>THE STORE IS WHERE THE SIZE LANDS, not the conversation: the message keeps its
  ///     inline part, so the request the producing turn builds still carries the bytes and the
  ///     model still sees what its tool just captured. What changes is the ROW.</para></summary>
  private async Task<IReadOnlyList<MessageMetaPart?>?> ToMetaPartsAsync(
      IReadOnlyList<MessagePart>? parts, string? sessionId, CancellationToken ct)
  {
    if (parts is not { Count: > 0 })
    {
      return null;
    }

    MessageMetaPart?[] entries = new MessageMetaPart?[parts.Count];
    for (int i = 0; i < parts.Count; i++)
    {
      entries[i] = await ToMetaPartAsync(parts[i], sessionId, ct).ConfigureAwait(false);
    }

    return entries;
  }

  private async Task<MessageMetaPart?> ToMetaPartAsync(MessagePart part, string? sessionId, CancellationToken ct) => part switch
  {
    MessagePart.ImagePart image when IsBelowThreshold(image.Base64Data) =>
        new(image.MediaType, Base64Data: image.Base64Data),
    MessagePart.ImagePart image => await PersistPayloadAsync(image, sessionId, ct).ConfigureAwait(false),
    MessagePart.ImageReferencePart reference => new(reference.MediaType, Path: reference.Path),
    _ => throw new InvalidOperationException(
        $"message part type {part.GetType().Name} has no meta_json representation."),
  };

  /// <summary>True when a base64 payload is small enough to stay in its row. Measured on the
  ///     DECODED length, which is the unit the threshold is declared in: a payload's text is a
  ///     third larger than its bytes, so measuring the text would move the boundary with the
  ///     encoding.</summary>
  private static bool IsBelowThreshold(string base64Data) =>
      ImagePartMarker.DecodedByteCount(base64Data) < ImageLimits.InlineThresholdBytes;

  /// <summary>Writes an over-threshold payload to the session's image store and returns the
  ///     entry that NAMES it.
  ///     <para>NO SINK RESOLVABLE IS NOT A FAILURE: a container composed without an image store
  ///     (a unit test, a legacy wiring, the catalog's read-only store) has nowhere to put a file,
  ///     so the payload keeps the inline shape it always had. Losing the picture would be a worse
  ///     answer than a large row.</para>
  ///     <para>A WIRED SINK THAT FAILS IS A DIFFERENT FACT: the file it was asked for is not
  ///     there, so NULL is returned - no reference names a file that was never written, and the
  ///     payload is NOT smuggled back into the row the reference existed to keep it out of. That
  ///     loss is recorded in the message's own text by <see
  ///     cref="ImagePartMarker.MarkerForUnstored"/>, which <see
  ///     cref="ContentNamingStoredImages"/> appends.</para></summary>
  private async Task<MessageMetaPart?> PersistPayloadAsync(MessagePart.ImagePart image,
      string? sessionId, CancellationToken ct)
  {
    if (_imagesFor?.Invoke(sessionId) is not { } store)
    {
      return new(image.MediaType, Base64Data: image.Base64Data);
    }

    Result<StoredImage> stored = await store
        .PersistBase64Async(image.MediaType, image.Base64Data, ct).ConfigureAwait(false);
    return stored.IsSuccess ? new MessageMetaPart(stored.Value.MediaType, Path: stored.Value.Path) : null;
  }



  /// <summary>Rebuilds conversation parts from their meta_json entries; empty stays null
  ///     so parts-less messages keep the legacy shape. A null entry is an image that did not
  ///     land - the store wrote no reference and kept no payload - so it contributes NO part, and
  ///     the message's own text is what says an image was there. An entry carrying neither
  ///     payload names no image and is a programmer error, never a silent drop.</summary>
  private static List<MessagePart>? FromMetaParts(IReadOnlyList<MessageMetaPart?>? entries)
  {
    if (entries is not { Count: > 0 })
    {
      return null;
    }

    List<MessagePart> parts = [.. entries.OfType<MessageMetaPart>().Select(FromMetaPart).OfType<MessagePart>()];
    return parts.Count > 0 ? parts : null;
  }


  /// <summary>The message's text with one line per image that became a FILE, naming the
  ///     absolute path, and one line per image that did NOT land, naming its media type and
  ///     size. The content column is what a transcript read hands back, so without these lines
  ///     the outcome of an image would live only in meta_json and nothing would tell the model
  ///     where the picture went - or that one was lost. The message's own text is untouched; an
  ///     image that stayed inline adds no line, because its bytes are the part.</summary>
  private static string ContentNamingStoredImages(string content,
      IReadOnlyList<MessagePart>? parts, IReadOnlyList<MessageMetaPart?>? entries)
  {
    if (parts is not { Count: > 0 } || entries is not { Count: > 0 })
    {
      return content;
    }

    StringBuilder named = new(content);
    for (int i = 0; i < parts.Count && i < entries.Count; i++)
    {
      if (parts[i] is MessagePart.ImagePart && entries[i] is { Path: { } path, MediaType: { } mediaType })
      {
        _ = named.Append('\n').Append(ImagePartMarker.MarkerForStored(mediaType, path));
      }
      else if (entries[i] is null && parts[i] is MessagePart.ImagePart unstored)
      {
        _ = named.Append('\n').Append(ImagePartMarker.MarkerForUnstored(unstored.MediaType,
            ImagePartMarker.DecodedByteCount(unstored.Base64Data)));
      }
    }

    return named.ToString();
  }

  /// <summary>The part an entry rebuilds to, or NULL for an entry that records a REMOVAL. V43 left
  ///     <see cref="MessageMetaPart.RemovedBytes"/> where a payload used to be, so the row still says
  ///     an image was there and how large it was; there is no longer a picture to hand a consumer,
  ///     and inventing one would be the lie the marker exists to prevent.
  ///     <para>IT REBUILDS TO NO PART rather than to a text part carrying the marker: the part
  ///     vocabulary has no meta representation for text, so a part invented here would make a
  ///     stripped transcript unpersistable - a prune or a flush of it would throw. The record
  ///     lives in meta_json, which is where the strip put it and where a reader can find it.</para>
  ///     </summary>
  private static MessagePart? FromMetaPart(MessageMetaPart entry) => entry switch
  {
    { Path: { } path } => new MessagePart.ImageReferencePart(path, entry.MediaType),
    { Base64Data: { } base64Data } => new MessagePart.ImagePart(entry.MediaType, base64Data),
    { RemovedBytes: not null } => null,
    _ => throw new InvalidOperationException(
        $"a meta_json part claiming media type '{entry.MediaType}' carries none of Base64Data, Path or RemovedBytes."),
  };

  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  /// <summary>Resolves the session's image store by session id. Null (legacy wiring, a unit
  ///     test) leaves every image inline in its row, which is the shape this store wrote before
  ///     references existed - the legacy-wiring rule every seam in this codebase follows.</summary>
  private readonly Func<string?, IImageStore?>? _imagesFor = imagesFor;

  /// <summary>Single-writer gate: serializes all mutating operations so concurrent
  ///     callers never race inside SQLite transactions (e.g. transcript seq allocation).
  ///     Reads stay direct — SQLite handles concurrent readers natively.</summary>
  private readonly SemaphoreSlim _writeGate = new(1, 1);

  public async Task<Result<string>> SaveAsync(AgentRecord record, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(record);
    if (RefuseUnnormalizedScope(record) is { } refusal)
    {
      return Result.Failure<string>(refusal);
    }

    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      _ = context.Agents.Add(ToRow(record));
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(record.Id.ToString());
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  public async Task<Result<string>> UpdateAsync(AgentRecord record, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(record);
    if (RefuseUnnormalizedScope(record) is { } refusal)
    {
      return Result.Failure<string>(refusal);
    }

    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      string id = record.Id.ToString();
      // Parentage and depth are not written here: they belong to a retired shape, and an
      // update that named them would rewrite columns this record does not carry.
      int updated = await context.Agents
          .Where(row => row.Id == id)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Status, (int)record.Status)
                  .SetProperty(row => row.FailureReason, record.FailureReason == null ? null : (int?)record.FailureReason.Value)
                  .SetProperty(row => row.ModelUsed, record.ModelUsed)
                  .SetProperty(row => row.Label, record.Label)
                  .SetProperty(row => row.TaskPrompt, record.TaskPrompt)
                  .SetProperty(row => row.CreatedAt, record.CreatedAt)
                  .SetProperty(row => row.CompletedAt, record.CompletedAt)
                  .SetProperty(row => row.FinalReport, record.FinalReport)
                  .SetProperty(row => row.WorkspaceId, record.WorkspaceId)
                  .SetProperty(row => row.Provider, record.Provider)
                  .SetProperty(row => row.Attempts, record.Attempts)
                  .SetProperty(row => row.Phase, record.Phase == null ? null : (int?)record.Phase.Value)
                  .SetProperty(row => row.Contract, record.Contract),
              ct).ConfigureAwait(false);
      return updated == 0
          ? Result.Failure<string>(NotFound(record.Id))
          : Result.Success(id);
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  public async Task<Result<AgentRecord>> GetAsync(AgentId id, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string key = id.ToString();
    AgentRow? row = await context.Agents
        .AsNoTracking()
        .SingleOrDefaultAsync(candidate => candidate.Id == key, ct).ConfigureAwait(false);
    return row is null
        ? Result.Failure<AgentRecord>(NotFound(id))
        : Result.Success(Map(row));
  }

  public async Task<Result<string>> AppendMessageAsync(AgentId id, Message message, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(message);
    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      string key = id.ToString();
      if (!await AgentExistsAsync(context, key, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<string>(NotFound(id));
      }

      // THE NEXT SEQ IS READ, NOT COMPUTED IN THE INSERT. The write gate serializes every
      // mutation in this process and the transaction holds the file, so nothing can take the
      // same seq between the read and the write.
      int next = (await context.AgentMessages
          .Where(row => row.AgentId == key)
          .MaxAsync(row => (int?)row.Seq, ct).ConfigureAwait(false) ?? -1) + 1;
      _ = context.AgentMessages.Add(await ToMessageRowAsync(key, next, message, ct).ConfigureAwait(false));
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(key);
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  /// <inheritdoc cref="IAgentStore.SetTitleIfAbsentAsync"/>
  public async Task<Result<string>> SetTitleIfAbsentAsync(AgentId id, string title, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(title);
    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      string key = id.ToString();
      AgentRow? row = await context.Agents
          .SingleOrDefaultAsync(candidate => candidate.Id == key, ct).ConfigureAwait(false);
      if (row is null)
      {
        return Result.Failure<string>(NotFound(id));
      }

      if (row.Title is not null)
      {
        return Result.Success(key);
      }

      row.Title = title;
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(key);
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  /// <inheritdoc cref="IAgentStore.SetPlanModeAsync"/>
  public async Task<Result<string>> SetPlanModeAsync(AgentId id, bool enabled, CancellationToken ct = default)
  {
    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      string key = id.ToString();
      AgentRow? row = await context.Agents
          .SingleOrDefaultAsync(candidate => candidate.Id == key, ct).ConfigureAwait(false);
      if (row is null)
      {
        return Result.Failure<string>(NotFound(id));
      }

      row.PlanMode = enabled;
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(key);
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  /// <inheritdoc cref="IAgentStore.ReplaceTranscriptAsync"/>
  public async Task<Result<string>> ReplaceTranscriptAsync(AgentId id, IReadOnlyList<Message> messages, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    if (messages.Count == 0)
    {
      return Result.Failure<string>(new DomainError("EmptyConversation",
        "The transcript replacement is empty; the transcript never becomes empty."));
    }

    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      string key = id.ToString();
      if (!await AgentExistsAsync(context, key, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<string>(NotFound(id));
      }

      _ = await context.AgentMessages
          .Where(row => row.AgentId == key)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      for (int seq = 0; seq < messages.Count; seq++)
      {
        _ = context.AgentMessages.Add(
            await ToMessageRowAsync(key, seq, messages[seq], ct).ConfigureAwait(false));
      }

      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(key);
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  public async Task<Result<IReadOnlyList<Message>>> GetTranscriptAsync(AgentId id, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string key = id.ToString();
    if (!await AgentExistsAsync(context, key, ct).ConfigureAwait(false))
    {
      return Result.Failure<IReadOnlyList<Message>>(NotFound(id));
    }

    List<MessageRow> rows = await context.AgentMessages
        .AsNoTracking()
        .Where(row => row.AgentId == key)
        .OrderBy(row => row.Seq)
        .Select(row => new MessageRow(row.Role, row.Content, row.MetaJson!))
        .ToListAsync(ct).ConfigureAwait(false);
    return Result.Success<IReadOnlyList<Message>>([.. rows.Select(MapMessage)]);
  }

  /// <summary>The transcript from <paramref name="fromSeq"/> onward.</summary>
  public async Task<Result<TranscriptTail>> GetTranscriptTailAsync(AgentId id, int fromSeq,
      CancellationToken ct = default)
  {
    // THIS ONE METHOD DOES NOT GO THROUGH EF, AND THE REASON IS MEASURED. It is the poll path:
    // a read that finds nothing new must cost a count, and a context plus a query costs three
    // times what the statement does - the allocation test beside this store fails otherwise.
    // The SQL is the shape it has always been, on the connection the database hands out.
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    string key = id.ToString();
    if (!await AgentExistsAsync(connection, key, ct).ConfigureAwait(false))
    {
      return Result.Failure<TranscriptTail>(NotFound(id));
    }

    using SqliteCommand command = connection.CreateCommand();
    // The COUNT comes first in the same statement so the total and the tail describe one
    // snapshot: two statements could straddle a concurrent append and report a count that
    // does not belong to the tail beside it.
    command.CommandText =
        """
        SELECT role, content, meta_json,
               (SELECT COUNT(*) FROM agent_messages WHERE agent_id=@id)
        FROM agent_messages WHERE agent_id=@id AND seq >= @from ORDER BY seq;
        """;
    _ = command.Parameters.AddWithValue("@id", key);
    _ = command.Parameters.AddWithValue("@from", fromSeq);
    List<Message> messages = [];
    long total = 0;
    using (SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
    {
      while (await reader.ReadAsync(ct).ConfigureAwait(false))
      {
        total = reader.GetInt64(3);
        messages.Add(MapMessage(new MessageRow(reader.GetString(0), reader.GetString(1), reader.GetString(2))));
      }
    }

    if (messages.Count == 0)
    {
      // No row carried the count, so the total is read on its own. This is the common case for
      // a poll that found nothing new, and it is one indexed count rather than a transcript.
      using SqliteCommand count = connection.CreateCommand();
      count.CommandText = "SELECT COUNT(*) FROM agent_messages WHERE agent_id=@id;";
      _ = count.Parameters.AddWithValue("@id", key);
      total = Convert.ToInt64(await count.ExecuteScalarAsync(ct).ConfigureAwait(false),
          CultureInfo.InvariantCulture);
    }

    return Result.Success(new TranscriptTail(messages, (int)total));
  }


  /// <summary>Every stored-image path the agent's PERSISTED transcript names - the reference
  ///     set an orphan sweep is measured against.
  ///     <para>READ FROM THE ROWS, NOT FROM THE CONVERSATION: a path that reached a row is what
  ///     survives a restart, and a path that reached only an in-memory message names nothing a
  ///     later process could resolve. That is also why the answer comes from meta_json: the
  ///     content column names a converted image's path only as a rendering convenience.</para>
  ///     <para>A ROW WHOSE META_JSON WILL NOT PARSE IS AN ERROR HERE, never a silent omission: a
  ///     sweep driven by an incomplete reference set would delete the picture that row's own
  ///     message is about.</para></summary>
  public async Task<Result<IReadOnlySet<string>>> GetStoredImagePathsAsync(AgentId id,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string key = id.ToString();
    if (!await AgentExistsAsync(context, key, ct).ConfigureAwait(false))
    {
      return Result.Failure<IReadOnlySet<string>>(NotFound(id));
    }

    List<string> payloads = await context.AgentMessages
        .AsNoTracking()
        .Where(row => row.AgentId == key && row.MetaJson != null)
        .Select(row => row.MetaJson!)
        .ToListAsync(ct).ConfigureAwait(false);
    List<string> paths = [];
    try
    {
      foreach (string payload in payloads)
      {
        MessageMeta meta = JsonSerializer.Deserialize<MessageMeta>(payload)!;
        paths.AddRange((meta.Parts ?? []).OfType<MessageMetaPart>()
            .Where(part => part.Path is not null)
            .Select(part => part.Path!));
      }
    }
    catch (JsonException ex)
    {
      return Result.Failure<IReadOnlySet<string>>(new DomainError("TranscriptUnreadable",
          $"agent {id}'s transcript holds a row whose meta_json is not readable, so the images it names cannot be known: {ex.Message}"));
    }

    // The set is case-insensitive because two spellings of one Windows path are one file: a
    // sweep told otherwise would delete a picture its own transcript still names.
    return Result.Success<IReadOnlySet<string>>(paths.ToHashSet(StringComparer.OrdinalIgnoreCase));
  }

  public async Task<Result<IReadOnlyList<AgentRecord>>> ListAllAsync(CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    List<AgentRow> rows = await context.Agents
        .AsNoTracking()
        .OrderBy(row => row.CreatedAt)
        .ToListAsync(ct).ConfigureAwait(false);
    return Result.Success<IReadOnlyList<AgentRecord>>([.. rows.Select(Map)]);
  }

  /// <summary>Reads one workspace's rows only: the Sessions catalog's scope lives in this
  ///     query, so a workspace with a thousand sessions never loads another workspace's
  ///     rows to discard them. The comparison is case-insensitive because two spellings of
  ///     one Windows directory are one workspace.</summary>
  public async Task<Result<IReadOnlyList<AgentRecord>>> ListByWorkspaceAsync(string workspaceId,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    List<AgentRow> rows = await context.Agents
        .AsNoTracking()
        .Where(row => EF.Functions.Collate(row.WorkspaceId, "NOCASE") == workspaceId)
        .OrderBy(row => row.CreatedAt)
        .ToListAsync(ct).ConfigureAwait(false);
    return Result.Success<IReadOnlyList<AgentRecord>>([.. rows.Select(Map)]);
  }

  /// <summary>Persists an agent domain event as an agent_events row (state_events-style append).
  ///     This is the <see cref="IAgentEventLog"/> implementation too: the reasoning trace
  ///     (issue #263) is an ordinary row here, which is what makes it telemetry — the
  ///     conversation table and the request builder never see it.</summary>
  public async Task<Result<string>> AppendEventAsync(AgentDomainEvent domainEvent, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(domainEvent);
    // The same single-writer gate every other mutation takes: a reasoning trace lands
    // while the transcript is being written, and two writers racing inside SQLite is
    // exactly what the gate exists to prevent.
    await _writeGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      _ = context.AgentEvents.Add(new AgentEventRow
      {
        AgentId = domainEvent.AgentId.ToString(),
        OccurredAt = domainEvent.OccurredAt,
        Type = EventTypeOf(domainEvent),
        PayloadJson = JsonSerializer.Serialize(domainEvent, domainEvent.GetType()),
      });
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(domainEvent.AgentId.ToString());
    }
    finally
    {
      _ = _writeGate.Release();
    }
  }

  /// <summary>Reloads an agent's persisted events in insertion order.</summary>
  public async Task<Result<IReadOnlyList<AgentDomainEvent>>> GetEventsAsync(AgentId agentId, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string key = agentId.ToString();
    List<StoredEventRow> rows = await context.AgentEvents
        .AsNoTracking()
        .Where(row => row.AgentId == key)
        .OrderBy(row => row.Id)
        .Select(row => new StoredEventRow(row.Type, row.PayloadJson))
        .ToListAsync(ct).ConfigureAwait(false);
    List<AgentDomainEvent> events = [];
    foreach (StoredEventRow row in rows)
    {
      AgentDomainEvent? domainEvent = row.Type switch
      {
        SpawnedEventType => JsonSerializer.Deserialize<AgentSpawned>(row.PayloadJson),
        CompletedEventType => JsonSerializer.Deserialize<AgentCompleted>(row.PayloadJson),
        ReasoningEventType => JsonSerializer.Deserialize<AgentReasoningRecorded>(row.PayloadJson),
        UsageEventType => JsonSerializer.Deserialize<AgentUsageRecorded>(row.PayloadJson),
        TurnMeasuredEventType => JsonSerializer.Deserialize<AgentTurnMeasured>(row.PayloadJson),
        _ => null,
      };
      if (domainEvent is null)
      {
        return Result.Failure<IReadOnlyList<AgentDomainEvent>>(
            new DomainError("UnknownEventType", $"agent event type '{row.Type}' is not recognized."));
      }

      events.Add(domainEvent);
    }

    return Result.Success<IReadOnlyList<AgentDomainEvent>>(events);
  }

  private static string EventTypeOf(AgentDomainEvent domainEvent)
      => domainEvent switch
      {
        AgentSpawned => SpawnedEventType,
        AgentCompleted => CompletedEventType,
        AgentReasoningRecorded => ReasoningEventType,
        AgentUsageRecorded => UsageEventType,
        AgentTurnMeasured => TurnMeasuredEventType,
        _ => throw new InvalidOperationException(
              $"unknown agent domain event type {domainEvent.GetType().Name}"),
      };

  private static async Task<bool> AgentExistsAsync(AppDbContext context, string id, CancellationToken ct) =>
      await context.Agents.AsNoTracking().AnyAsync(row => row.Id == id, ct).ConfigureAwait(false);
  /// <summary>Whether the agent row exists, for the paths that read the transcript directly.
  ///     </summary>
  private static async Task<bool> AgentExistsAsync(SqliteConnection connection, string id,
      CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM agents WHERE id=@id;";
    _ = command.Parameters.AddWithValue("@id", id);
    return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
        CultureInfo.InvariantCulture) > 0;
  }

  /// <summary>Builds the row for one message, persisting any over-threshold image payload first.
  ///     </summary>
  private async Task<AgentMessageRow> ToMessageRowAsync(string agentId, int seq, Message message,
      CancellationToken ct)
  {
    IReadOnlyList<MessageMetaPart?>? parts = await ToMetaPartsAsync(
        message.Parts, agentId, ct).ConfigureAwait(false);
    return new AgentMessageRow
    {
      AgentId = agentId,
      Seq = seq,
      Role = message.Role.ToString(),
      Content = ContentNamingStoredImages(message.Content, message.Parts, parts),
      MetaJson = JsonSerializer.Serialize(
          new MessageMeta(message.Timestamp, message.ToolCalls, message.ToolCallId, parts,
              message.UserMessageId, message.ReasoningJson)),
    };
  }

  /// <summary>Rebuilds one stored message from its row.</summary>
  private static Message MapMessage(MessageRow row)
  {
    MessageMeta meta = JsonSerializer.Deserialize<MessageMeta>(row.MetaJson)!;
    return new Message(
        Enum.Parse<Role>(row.Role),
        row.Content,
        meta.Timestamp,
        meta.ToolCalls,
        meta.ToolCallId,
        Parts: FromMetaParts(meta.Parts),
        UserMessageId: meta.UserMessageId,
        ReasoningJson: meta.ReasoningJson);
  }

  /// <summary>The named refusal for a row whose workspace id is a second spelling of one
  ///     directory, or null when the row is writable. A row with no workspace is writable: the
  ///     stamp is optional, and only a present one has to be an identity.</summary>
  /// <param name="record">The row about to be written.</param>
  private static DomainError? RefuseUnnormalizedScope(AgentRecord record)
  {
    if (record.WorkspaceId is not { } workspaceId)
    {
      return null;
    }

    string normalized = WorkspaceIdentity.Normalize(workspaceId);
    return string.Equals(workspaceId, normalized, StringComparison.Ordinal)
        ? null
        : new DomainError("WorkspaceNotNormalized",
            $"the agent row's workspace id '{workspaceId}' is not a normalized workspace identity; the normalized form is '{normalized}'.");
  }

  private static AgentRow ToRow(AgentRecord record) => new()
  {
    Id = record.Id.ToString(),
    Status = (int)record.Status,
    FailureReason = record.FailureReason is { } failure ? (int)failure : null,
    ModelUsed = record.ModelUsed,
    Label = record.Label,
    TaskPrompt = record.TaskPrompt,
    CreatedAt = record.CreatedAt,
    CompletedAt = record.CompletedAt,
    FinalReport = record.FinalReport,
    WorkspaceId = record.WorkspaceId,
    Provider = record.Provider,
    Attempts = record.Attempts,
    Phase = record.Phase is { } phase ? (int)phase : null,
    Contract = record.Contract,
    Title = record.Title,
    PlanMode = record.PlanMode,
  };

  private static AgentRecord Map(AgentRow row) => new(
      new AgentId(Guid.Parse(row.Id)),
      (AgentStatus)row.Status,
      row.FailureReason is { } failure ? (AgentFailureReason)failure : null,
      row.ModelUsed,
      row.Label,
      row.TaskPrompt,
      row.CreatedAt,
      row.CompletedAt,
      row.FinalReport,
      row.WorkspaceId,
      row.Provider,
      row.Attempts,
      row.Phase is { } phase ? (AgentPhase)phase : null,
      row.Contract,
      row.Title,
      row.PlanMode);

  private static DomainError NotFound(AgentId id)
      => new("NotFound", $"agent {id} was not found.");

  /// <summary>One stored message as the transcript reads it.</summary>
  private sealed record MessageRow(string Role, string Content, string MetaJson);

  /// <summary>One tail row: the message columns plus the transcript's total, from one statement.</summary>
  /// <summary>One stored domain event as the log reads it.</summary>
  private sealed record StoredEventRow(string Type, string PayloadJson);
}
#pragma warning restore CA1001 // Types that own disposable fields should be disposable
