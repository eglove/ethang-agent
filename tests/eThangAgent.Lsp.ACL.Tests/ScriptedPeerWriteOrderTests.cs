using System.Text;
using eThangAgent.Lsp.ACL;

namespace eThangAgent.Lsp.ACL.Tests;

/// <summary>The scripted-peer seam answers only after the client's outgoing message has reached
///     the output stream, so a test asserting on the written request never races the write.</summary>
public class ScriptedPeerWriteOrderTests
{
  [Fact]
  public async Task Answer_IsDeliveredOnlyAfterTheOutgoingMessageIsWritten()
  {
    using GateStream output = new();
    using MemoryStream input = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromSeconds(5));
    transport.EnqueueIncomingForTest(/*lang=json,strict*/ "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":null}");

    Task<LspRequestResult> send = transport.SendRequestAsync(
        "textDocument/rename", /*lang=json,strict*/ "{\"newName\":\"Bar\"}", TestContext.Current.CancellationToken);
    await output.WriteStarted.WaitAsync(TestContext.Current.CancellationToken);

    Assert.False(send.IsCompleted, "the scripted answer arrived before the request was written");
    output.AllowWrites();

    LspRequestResult result = await send;
    Assert.True(result.IsSuccess, result.ErrorMessage);
    string written = Encoding.UTF8.GetString(output.ToArray());
    Assert.Contains("textDocument/rename", written, StringComparison.Ordinal);
    Assert.Contains("newName", written, StringComparison.Ordinal);
  }

  /// <summary>An output stream whose asynchronous writes wait until the test releases them:
  ///     the write is observably started and held, so the answer's timing is controlled.</summary>
  private sealed class GateStream : MemoryStream
  {
    private readonly TaskCompletionSource _writeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WriteStarted => _writeStarted.Task;

    public void AllowWrites() => _ = _release.TrySetResult();

    public override void Write(byte[] buffer, int offset, int count)
    {
      _ = _writeStarted.TrySetResult();
      base.Write(buffer, offset, count);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
      _ = _writeStarted.TrySetResult();
      await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
      await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }
  }
}
