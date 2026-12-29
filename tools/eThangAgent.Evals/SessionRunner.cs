using System.Diagnostics;
using System.Globalization;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Evals;

/// <summary>What one session produced: the skills it activated, the model that served it, the
///     failure that stopped it, and its cost side - wall time and tool calls made.</summary>
/// <param name="Activated">The skill names the session activated.</param>
/// <param name="ModelUsed">The model the session's root row records.</param>
/// <param name="Error">The session's failure, or null when it completed.</param>
/// <param name="WallSeconds">How long the turn took.</param>
/// <param name="ToolCalls">How many tool calls the model made.</param>
/// <param name="Programs">The exec program texts the session's tool calls ran.</param>
internal sealed record SessionOutcome(IReadOnlyList<string> Activated, string? ModelUsed, string? Error,
    double WallSeconds, int ToolCalls, IReadOnlyList<string> Programs);

/// <summary>One session request: the model under test, the turn's deadline, and the sampling
///     the session is pinned to.</summary>
/// <param name="Model">The model under test.</param>
/// <param name="BudgetSeconds">The turn's deadline.</param>
/// <param name="Temperature">The sampling temperature, or null for the session default.</param>
/// <param name="Seed">The sampling seed, or null for the session default.</param>
internal sealed record SessionRequest(string Model, int BudgetSeconds, float? Temperature = null, int? Seed = null);

/// <summary>Drives one full-harness session in an existing workspace: creates the session
///     anchored there, selects the model under test, sends the prompt under the budget,
///     persists the exchange, and reads back the activated skills, the model that served the
///     turn, and the cost side.</summary>
internal static class SessionRunner
{
  /// <summary>Runs one prompt in <paramref name="workspacePath"/>.</summary>
  /// <param name="workspacePath">The workspace the session works in.</param>
  /// <param name="prompt">The user message to send.</param>
  /// <param name="settings">The eval settings, carrying the local server address.</param>
  /// <param name="database">The eval's own app database.</param>
  /// <param name="request">The model, the deadline, and the sampling.</param>
  public static async Task<SessionOutcome> RunAsync(string workspacePath, string prompt,
      AgentSettings settings, AppDatabase database, SessionRequest request)
  {
    ArgumentNullException.ThrowIfNull(request);
    int budgetSeconds = request.BudgetSeconds;
    string model = request.Model;
    AgentSessionFactory factory = new(settings, database);
    using CancellationTokenSource budget = new(TimeSpan.FromSeconds(budgetSeconds));
    AgentSession? session = null;
    Stopwatch clock = Stopwatch.StartNew();
    try
    {
      Result<AgentSession> created = await factory.CreateAsync(workspacePath, Providers.Local).ConfigureAwait(false);
      if (!created.IsSuccess)
      {
        return new SessionOutcome([], null, $"[{created.Error.Code}] {created.Error.Message}", clock.Elapsed.TotalSeconds, 0, []);
      }

      session = created.Value;
      session.Preferences?.Entries = [new ModelSelectionEntry(model, Providers.Local)];
      session.Preferences?.Temperature = request.Temperature;
      session.Preferences?.Seed = request.Seed;

      Result<string> result;
      try
      {
        result = await session.Handler.Handle(new SendMessageCommand(prompt), ct: budget.Token).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        return new SessionOutcome([], null,
            string.Create(CultureInfo.InvariantCulture, $"prompt budget exhausted after {budgetSeconds}s - the turn was cancelled before completing"),
            clock.Elapsed.TotalSeconds, ToolCalls(session), ToolSearch.Programs(session.Conversation.Messages));
      }

      if (!result.IsSuccess)
      {
        string catalog = await CatalogStateAsync(session).ConfigureAwait(false);
        return new SessionOutcome([], null, $"[{result.Error.Code}] {result.Error.Message} ({catalog})", clock.Elapsed.TotalSeconds, ToolCalls(session), ToolSearch.Programs(session.Conversation.Messages));
      }

      await session.Lifecycle.AppendExchangeAsync(
          session.RootId, session.Conversation, alreadyPersisted: 0, assistantText: result.Value ?? string.Empty,
          reportError => Console.Error.WriteLine(reportError)).ConfigureAwait(false);
      await session.Lifecycle.CompleteAsync(
          session.RootId, reportError => Console.Error.WriteLine(reportError)).ConfigureAwait(false);
      string modelUsed = await ReadModelUsedAsync(database, session.RootId).ConfigureAwait(false);
      return new SessionOutcome(SkillActivation.Extract(session.Conversation.Messages), modelUsed, null,
          clock.Elapsed.TotalSeconds, ToolCalls(session), ToolSearch.Programs(session.Conversation.Messages));
    }
    // Named decision (CA1031): one prompt's fault is a per-row report, never a run abort.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(ex.ToString()).ConfigureAwait(false);
      return new SessionOutcome([], null, ex.Message, clock.Elapsed.TotalSeconds, session is null ? 0 : ToolCalls(session), []);
    }
#pragma warning restore CA1031 // Do not catch general exception types
    finally
    {
      if (session is not null)
      {
        await session.Services.DisposeAsync().ConfigureAwait(false);
      }
    }
  }

  /// <summary>What the session's local catalog answers, for a failure that names the catalog:
  ///     the entry count with each model's window, or the catalog's own refusal.</summary>
  private static async Task<string> CatalogStateAsync(AgentSession session)
  {
    IModelProviderResolver resolver = session.Services.GetRequiredService<IModelProviderResolver>();
    Result<IModelCatalog> catalog = resolver.Catalog(Providers.Local);
    if (!catalog.IsSuccess)
    {
      return $"local catalog: [{catalog.Error.Code}] {catalog.Error.Message}";
    }

    Result<IReadOnlyList<ModelProviderEntry>> entries = await catalog.Value.GetAsync().ConfigureAwait(false);
    return entries.IsSuccess
        ? "local catalog: " + string.Join(", ", entries.Value.Select(entry => $"{entry.ModelId} (window {entry.ContextLength})"))
        : $"local catalog read failed: [{entries.Error.Code}] {entries.Error.Message}";
  }

  /// <summary>How many tool calls the conversation carries.</summary>
  private static int ToolCalls(AgentSession session) =>
      session.Conversation.Messages.Sum(message => message.ToolCalls?.Count ?? 0);

  /// <summary>Reads the root row's model_used stamp, which the root resolver updates at model
  ///     selection.</summary>
  private static async Task<string> ReadModelUsedAsync(AppDatabase database, AgentId sessionId)
  {
    SqliteAgentStore store = new(database);
    Result<AgentRecord> record = await store.GetAsync(sessionId).ConfigureAwait(false);
    return record.IsSuccess ? record.Value.ModelUsed : "unknown";
  }
}
