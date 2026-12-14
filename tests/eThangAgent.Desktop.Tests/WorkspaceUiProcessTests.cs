using System.Net;
using System.Net.Http.Headers;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Desktop.Tests;

/// <summary>The launcher's contract with the server it starts: the server keeps answering
///     however many requests the workspace's page makes.
///     <para>THE LAUNCHER READS ONE LINE OF THE SERVER'S OUTPUT AND HANDS THE REST TO A DRAIN.
///     A server whose output nobody reads fills the pipe buffer within a few hundred requests,
///     and the request thread that writes blocks - so every route stops answering, not only
///     the one the page was calling.</para></summary>
[Trait("Category", "Process")]
public sealed class WorkspaceUiProcessTests
{
  /// <summary>How many requests the server answers: well past the number that fills a pipe
  ///     with one log pair per request.</summary>
  private const int Requests = 600;

  [Fact]
  public async Task Requests_AllAnswer_WhileThePageReadsManyFiles()
  {
    string root = TestTempRoot.CreateDirectory("ethang-ui-process").FullName;
    string workspace = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
    string ui = Directory.CreateDirectory(Path.Combine(workspace, ".ethang", "ui")).FullName;
    await File.WriteAllTextAsync(Path.Combine(ui, "main.ts"), "export const x = 1;",
        TestContext.Current.CancellationToken);

    Result<WorkspaceUiEndpoint> started = await WorkspaceUiProcess.StartAsync(workspace,
        Path.Combine(root, "app.db"), TestContext.Current.CancellationToken);
    Assert.True(started.IsSuccess, started.IsSuccess ? string.Empty : started.Error.Message);

    WorkspaceUiEndpoint endpoint = started.Value;
    try
    {
      using HttpClient client = new() { BaseAddress = new Uri(endpoint.PageAddress, "/") };
      client.DefaultRequestHeaders.Authorization =
          new AuthenticationHeaderValue("Bearer", endpoint.BearerToken);

      for (int request = 0; request < Requests; request++)
      {
        using HttpResponseMessage response = await client.GetAsync(
            new Uri("/v1/health", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      }
    }
    finally
    {
      if (endpoint.Server is { } server)
      {
        await server.DisposeAsync();
      }
    }
  }
}
