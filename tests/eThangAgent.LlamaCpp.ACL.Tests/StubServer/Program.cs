using System.Net;
using System.Text;

// Stub llama-server for the process-host tests: binds the loopback port named by --port and
// answers /health the way llama.cpp does. The alias chooses the behaviour: 'fail' prints a
// diagnostic and exits before listening, 'loading' answers 503 to the first two health checks,
// and anything else is ready at once.
int port = 0;
string alias = string.Empty;
for (int i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--port")
    {
        _ = int.TryParse(args[i + 1], out port);
    }

    if (args[i] == "--alias")
    {
        alias = args[i + 1];
    }
}

if (port == 0)
{
    return 2;
}

if (alias == "fail")
{
    await Console.Error.WriteLineAsync("stub: model file is not a GGUF");
    return 3;
}

HttpListener listener = new();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
int healthCalls = 0;
while (listener.IsListening)
{
    HttpListenerContext context = await listener.GetContextAsync();
    string path = context.Request.Url?.AbsolutePath ?? string.Empty;
    if (path == "/health")
    {
        healthCalls++;
        bool ready = alias != "loading" || healthCalls > 2;
        context.Response.StatusCode = ready ? 200 : 503;
        byte[] body = Encoding.UTF8.GetBytes(
            ready ? "{\"status\":\"ok\"}" : "{\"status\":\"loading model\"}");
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = body.Length;
        await context.Response.OutputStream.WriteAsync(body);
    }
    else
    {
        context.Response.StatusCode = 404;
    }

    context.Response.Close();
}

return 0;
