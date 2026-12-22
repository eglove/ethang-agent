using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Sends one HTTP(S) request and returns the response. The implementation follows
///     redirects, enforces a body size cap, and rejects binary bodies with a typed error;
///     transport failures are typed errors, never exceptions.</summary>
public interface IHttpRequestAccess
{
  Task<Result<HttpResponse>> SendAsync(HttpRequestSpec spec, CancellationToken ct = default);
}
