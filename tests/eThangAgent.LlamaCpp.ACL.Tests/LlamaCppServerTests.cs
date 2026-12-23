using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it

namespace eThangAgent.LlamaCpp.ACL.Tests;

[Trait("Category", "Process")]
public sealed class LlamaCppServerTests
{
  [Fact]
  public async Task Start_ReturnsTheAddressOnceTheServerAnswersItsHealthCheck()
  {
    LlamaCppInstallation installation = new(StubServerBuilder.Build());
    InstalledModel model = Model("tiny-Q4_K_M");
    using HttpClient http = new();
    using LlamaCppServer server = new(http);

    Result<Uri> started = await server.StartAsync(installation, model,
        ct: TestContext.Current.CancellationToken);

    Assert.True(started.IsSuccess);
    Assert.True(server.IsRunning);
    Assert.Equal(started.Value, server.Address);
    Assert.Equal(model, server.RunningModel);
    using HttpResponseMessage health = await http.GetAsync(new Uri(started.Value, "health"),
        TestContext.Current.CancellationToken);
    Assert.True(health.IsSuccessStatusCode);
  }

  [Fact]
  public async Task Start_WaitsThroughTheLoadingAnswers()
  {
    LlamaCppInstallation installation = new(StubServerBuilder.Build());
    using HttpClient http = new();
    using LlamaCppServer server = new(http);

    Result<Uri> started = await server.StartAsync(installation, Model("loading"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(started.IsSuccess);
  }

  [Fact]
  public async Task Start_ReportsWhatTheProcessWroteWhenItExitsBeforeItIsReady()
  {
    LlamaCppInstallation installation = new(StubServerBuilder.Build());
    using HttpClient http = new();
    using LlamaCppServer server = new(http);

    Result<Uri> started = await server.StartAsync(installation, Model("fail"),
        ct: TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal(LlamaCppServer.StartFailedCode, started.Error.Code);
    Assert.Contains("not a GGUF", started.Error.Message, StringComparison.Ordinal);
    Assert.False(server.IsRunning);
  }

  [Fact]
  public async Task Start_ReportsAnExecutableThatCannotRun()
  {
    LlamaCppInstallation installation = new(Path.Combine(TestTempRoot.Root, "missing-llama-server.exe"));
    using HttpClient http = new();
    using LlamaCppServer server = new(http);

    Result<Uri> started = await server.StartAsync(installation, Model("tiny"),
        ct: TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal(LlamaCppServer.StartFailedCode, started.Error.Code);
  }

  [Fact]
  public async Task Stop_EndsTheProcessAndClearsTheAddress()
  {
    LlamaCppInstallation installation = new(StubServerBuilder.Build());
    using HttpClient http = new();
    using LlamaCppServer server = new(http);
    Result<Uri> started = await server.StartAsync(installation, Model("tiny"),
        ct: TestContext.Current.CancellationToken);
    Assert.True(started.IsSuccess);

    await server.StopAsync(TestContext.Current.CancellationToken);

    Assert.False(server.IsRunning);
    Assert.Null(server.Address);
    Assert.Null(server.RunningModel);
  }

  private static InstalledModel Model(string alias)
      => new(alias + ".gguf", Path.Combine(TestTempRoot.Root, alias + ".gguf"), 16, "Q4_K_M");
}
