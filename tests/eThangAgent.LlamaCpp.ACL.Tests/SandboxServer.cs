using System.Net;
using System.Net.Sockets;
using System.Text;

namespace eThangAgent.LlamaCpp.ACL.Tests;

/// <summary>Tiny in-process HTTP server for the catalog and download tests: real HTTP over
///     loopback, no external network. One handler delegate per server.</summary>
internal sealed class SandboxServer : IDisposable
{
  private const int MaxBindAttempts = 5;
  private readonly HttpListener _listener;
  private bool _disposed;

  public Uri BaseUrl { get; }

  public SandboxServer(Action<HttpListenerContext> respond)
  {
    Uri baseUri = null!;
    HttpListener listener = null!;
    for (int attempt = 1; attempt <= MaxBindAttempts; attempt++)
    {
      listener = new HttpListener();
      int port = FreePort();
      string prefix = $"http://127.0.0.1:{port}/";
      listener.Prefixes.Add(prefix);
      baseUri = new Uri(prefix);
      try
      {
        listener.Start();
        break;
      }
      catch (HttpListenerException) when (attempt < MaxBindAttempts)
      {
        listener.Close();
      }
    }

    _listener = listener;
    BaseUrl = baseUri;
    _ = Task.Run(() =>
    {
      while (_listener.IsListening)
      {
        try
        {
          HttpListenerContext context = _listener.GetContext();
          respond(context);
          context.Response.Close();
        }
        catch (HttpListenerException) when (_disposed)
        {
          break;
        }
        catch (HttpListenerException)
        {
          break;
        }
        catch (ObjectDisposedException)
        {
          break;
        }
      }
    });
  }

  public static SandboxServer Serving(string contentType, string body, int status = 200)
      => new(context =>
      {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
      });

  private static int FreePort()
  {
    using TcpListener listener = new(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _listener.Stop();
    _listener.Close();
  }
}
