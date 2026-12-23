using System.Net;
using System.Text;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it
// JSON002 fires only in the format/IDE host, which cannot see that these literals are wire
// fixtures under test - the pragma pair is the repo's named decision for hand-written shapes.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.Local.ACL.Tests;

/// <summary>Finding the local model servers running on this machine: every well-known loopback
///     address is asked for the OpenAI-compatible model list, and a server is found because it
///     answered that list - never because the harness knows anything about the app behind it.
///     <para>A DETECTION CONFIGURES NOTHING: the discovery reports what answered and the
///     settings surface is what turns one of those answers into an address.</para></summary>
public class LocalServerDiscoveryTests
{
  private const string OneModel = """
    { "object": "list", "data": [ { "id": "qwen4-35b-a3b", "object": "model" } ] }
    """;

  private const string TwoModels = """
    { "object": "list", "data": [
        { "id": "qwen4-35b-a3b", "object": "model" },
        { "id": "llama-3.1-8b-instruct", "object": "model" } ] }
    """;

  private static KnownLocalServer Server(string name, string address)
      => new(name, new Uri(address));

  private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
      => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

  /// <summary>The model list one port answers with, so a test can tell two servers apart.</summary>
  /// <param name="port">The port the request went to.</param>
  private static string BodyFor(int port) => port == 9931 ? OneModel : TwoModels;

  [Fact]
  public async Task EveryKnownServer_IsProbed_AndTheOnesThatAnsweredAreReportedInOrder()
  {
    FakeHttpMessageHandler handler = new(request =>
        request.RequestUri!.AbsolutePath == "/v1/models"
            ? Json(BodyFor(request.RequestUri.Port))
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    LocalServerDiscovery discovery = new(new HttpClient(handler));

    IReadOnlyList<DiscoveredLocalServer> found =
        await discovery.DiscoverAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["Llama (llama.app)", "LM Studio", "Ollama", "vLLM"],
        found.Select(server => server.Name));
    Assert.Equal(["http://127.0.0.1:9931", "http://127.0.0.1:1234",
        "http://127.0.0.1:11434", "http://127.0.0.1:8000"],
        found.Select(server => server.AddressText));
    Assert.Equal([1, 2, 2, 2], found.Select(server => server.ModelCount));
    Assert.Equal("1 model", found[0].ModelCountText);
    Assert.Equal("2 models", found[1].ModelCountText);
  }

  [Fact]
  public async Task AServerThatIsNotListening_IsNotReported_AndDoesNotHideTheOthers()
  {
    FakeHttpMessageHandler handler = new(request =>
        request.RequestUri!.Port == 11434
            ? throw new HttpRequestException("connection refused")
            : Json(OneModel));
    LocalServerDiscovery discovery = new(new HttpClient(handler));

    IReadOnlyList<DiscoveredLocalServer> found =
        await discovery.DiscoverAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["Llama (llama.app)", "LM Studio", "vLLM"],
        found.Select(server => server.Name));
  }

  [Fact]
  public async Task AServerThatAnswersSomethingElse_IsNotReported()
  {
    FakeHttpMessageHandler handler = new(_ => Json("{ \"hello\": \"world\" }"));
    LocalServerDiscovery discovery = new(new HttpClient(handler));

    IReadOnlyList<DiscoveredLocalServer> found =
        await discovery.DiscoverAsync(TestContext.Current.CancellationToken);

    Assert.Empty(found);
  }

  [Fact]
  public async Task AServerThatAnswersWithAnError_IsNotReported()
  {
    FakeHttpMessageHandler handler = new(_ => Json(OneModel, HttpStatusCode.InternalServerError));
    LocalServerDiscovery discovery = new(new HttpClient(handler));

    IReadOnlyList<DiscoveredLocalServer> found =
        await discovery.DiscoverAsync(TestContext.Current.CancellationToken);

    Assert.Empty(found);
  }

  [Fact]
  public async Task AServerThatAcceptsAndNeverAnswers_IsNotReported_WithinTheProbeBound()
  {
    FakeHttpMessageHandler handler = new(_ => throw new TaskCanceledException("stalled"));
    LocalServerDiscovery discovery = new(new HttpClient(handler), TimeSpan.FromMilliseconds(50));

    IReadOnlyList<DiscoveredLocalServer> found =
        await discovery.DiscoverAsync(TestContext.Current.CancellationToken);

    Assert.Empty(found);
  }

  [Fact]
  public async Task AnAddressThatIsNotLoopback_IsNeverProbed()
  {
    FakeHttpMessageHandler handler = new(_ => Json(OneModel));
    LocalServerDiscovery discovery = new(new HttpClient(handler));

    IReadOnlyList<DiscoveredLocalServer> found = await discovery.DiscoverAsync(
        [Server("Elsewhere", "http://192.168.1.9:1234/")],
        TestContext.Current.CancellationToken);

    Assert.Empty(found);
    Assert.Equal(0, handler.CallCount);
  }

  [Fact]
  public async Task TheModelListIsReadFromTheServersRoot_WhateverPathTheAddressCarries()
  {
    List<string> paths = [];
    FakeHttpMessageHandler handler = new(request =>
    {
      paths.Add(request.RequestUri!.AbsolutePath);
      return Json(OneModel);
    });
    LocalServerDiscovery discovery = new(new HttpClient(handler));

    _ = await discovery.DiscoverAsync([Server("Proxied", "http://127.0.0.1:1234/proxy/")],
        TestContext.Current.CancellationToken);

    Assert.Equal(["/proxy/v1/models"], paths);
  }
}
