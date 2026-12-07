using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain;

/// <summary>The endpoint-refusal ledger's seam: what the harness has recently been told, by the
///     wire, about which providers cannot serve which models.
///     <para>WHY THIS IS DURABLE RATHER THAN IN MEMORY. A refusal is learned inside one
///     attempt's provider object, and that object is created per attempt - so a field on it
///     would be forgotten before the next turn could use it. The record has to outlive the
///     call that learned it, and the harness keeps nothing on disk outside its own database,
///     so it is a row.</para>
///     <para>WRITES ARE THE ACL'S, READS ARE THE ORDER'S. The OpenRouter ACL records what the
///     wire said; the Cheapest order reads the refusals in force and drops those endpoints.
///     Nothing here decides how long a refusal lasts.</para></summary>
public interface IEndpointRefusalStore
{
  /// <summary>Records that <paramref name="refusal"/>'s provider refused a call for its
  ///     model, replacing any earlier refusal for the same model and provider.
  ///     <para>A SECOND REFUSAL REPLACES THE FIRST rather than accumulating: the provider has
  ///     just said it is still out of capacity, so the newer window is the true one and keeping
  ///     the older expiry would re-try it sooner than the provider asked.</para></summary>
  /// <param name="workspaceId">The workspace the refusal was seen in.</param>
  /// <param name="refusal">The refusal to record.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> RecordAsync(string workspaceId, EndpointRefusal refusal,
      CancellationToken ct = default);

  /// <summary>The refusals still in force at <paramref name="now"/> for one workspace.
  ///     <para>AN EMPTY ANSWER IS NOT A FAILURE: a workspace that has seen no refusal has
  ///     nothing to drop, which is the ordinary state.</para></summary>
  /// <param name="workspaceId">The workspace whose refusals are read.</param>
  /// <param name="now">The instant a refusal must still be in force at.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<EndpointRefusals>> ReadAsync(string workspaceId, DateTimeOffset now,
      CancellationToken ct = default);
}
