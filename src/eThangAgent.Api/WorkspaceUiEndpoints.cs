using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace eThangAgent.Api;

/// <summary>The surface a workspace's own UI is served on and reads through.
///     <para>IT IS THE SAME SERVER, THE SAME ORIGIN AND THE SAME TOKEN as the agent surface,
///     so the page is an ordinary client: it opens sessions, sends messages and reads its
///     workspace with no bridge, no host object and nothing a browser could not do.
///     </para></summary>
internal static class WorkspaceUiEndpoints
{
  /// <summary>Maps the UI's routes.</summary>
  /// <param name="app">The application to map onto.</param>
  internal static void Map(WebApplication app)
  {
    ArgumentNullException.ThrowIfNull(app);

    _ = app.MapGet(WorkspaceUiPage.IndexPath, IndexAsync)
        .WithSummary("Serves the workspace UI's HTML shell, or the compiler's complaint.");

    _ = app.MapGet(WorkspaceUiPage.JavaScriptPath, ScriptAsync)
        .WithSummary("Serves the workspace UI's compiled module.");

    _ = app.MapGet(WorkspaceUiPage.CssPath, StyleAsync)
        .WithSummary("Serves the workspace UI's compiled stylesheet.");

    _ = app.MapPost(WorkspaceUiPage.RebuildPath, RebuildAsync)
        .WithSummary("Compiles the workspace UI again, discarding the cached module.");

    _ = app.MapGet(WorkspaceUiPage.TreePath, Tree)
        .WithSummary("Lists one directory of the workspace.");

    _ = app.MapGet(WorkspaceUiPage.FilePath, ReadFile)
        .WithSummary("Reads one text file of the workspace.");
  }

  /// <summary>The shell. A source that does not compile is a page saying so, not a blank
  ///     pane.</summary>
  private static async Task<IResult> IndexAsync(WorkspaceUiHost host, HttpContext context,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(host);
    ArgumentNullException.ThrowIfNull(context);
    NoStore(context);

    // A WORKSPACE WITH NO UI IS A PAGE SAYING SO, not a blank pane: the tab only exists when
    // the directory does, so reaching this is a source that was deleted under an open tab.
    Result<WorkspaceUiBundle> bundle = host.HasUi
        ? await host.BundleAsync(false, ct).ConfigureAwait(false)
        : Result.Failure<WorkspaceUiBundle>(host.LocateError ?? new DomainError("UiNotPresent",
            "this workspace has no UI: it needs a .ethang/ui/main.ts."));

    string html = bundle.IsSuccess
        ? WorkspaceUiPage.Render(bundle.Value, host.BearerToken)
        : WorkspaceUiPage.RenderFailure(bundle.Error);
    return Results.Content(html, "text/html");
  }

  /// <summary>The compiled module.</summary>
  private static async Task<IResult> ScriptAsync(WorkspaceUiHost host, HttpContext context,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(host);
    ArgumentNullException.ThrowIfNull(context);
    NoStore(context);

    Result<WorkspaceUiBundle> bundle = await host.BundleAsync(false, ct).ConfigureAwait(false);
    return bundle.IsSuccess
        ? Results.Content(bundle.Value.JavaScript, "text/javascript")
        : Results.Text(bundle.Error.Message, "text/plain", statusCode: 500);
  }

  /// <summary>The compiled stylesheet, or a 404 when the source imported none.</summary>
  private static async Task<IResult> StyleAsync(WorkspaceUiHost host, HttpContext context,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(host);
    ArgumentNullException.ThrowIfNull(context);
    NoStore(context);

    Result<WorkspaceUiBundle> bundle = await host.BundleAsync(false, ct).ConfigureAwait(false);
    return bundle switch
    {
      { IsSuccess: false } => Results.Text(bundle.Error.Message, "text/plain", statusCode: 500),
      { Value.Css: { } css } => Results.Content(css, "text/css"),
      _ => Results.NotFound(),
    };
  }

  /// <summary>Compiles again. The panel sends this when the source changes under it.
  ///     </summary>
  private static async Task<IResult> RebuildAsync(WorkspaceUiHost host, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(host);

    Result<WorkspaceUiBundle> bundle = await host.BundleAsync(true, ct).ConfigureAwait(false);
    return bundle.IsSuccess
        ? Results.Ok(new RebuildResponse(true, null))
        : Results.Json(new RebuildResponse(false, bundle.Error.Message),
            statusCode: StatusCodes.Status400BadRequest);
  }

  /// <summary>Marks a response uncacheable. The shell and its assets keep their URLs
  ///     across a rebuild, so a cached copy is the previous module shown again.</summary>
  /// <param name="context">The response to mark.</param>
  private static void NoStore(HttpContext context) =>
      context.Response.Headers.CacheControl = "no-store";

  /// <summary>One directory of the workspace.</summary>
  private static IResult Tree(WorkspaceUiHost host, string? path)
  {
    ArgumentNullException.ThrowIfNull(host);

    Result<IReadOnlyList<WorkspaceUiFileEntry>> listed = host.List(path);
    return listed.IsSuccess
        ? Results.Ok(new TreeResponse([.. listed.Value.Select(static entry =>
            new TreeEntry(entry.Path, entry.Name, entry.IsDirectory))]))
        : Results.Json(new ErrorResponse(listed.Error.Code, listed.Error.Message),
            statusCode: StatusCodes.Status400BadRequest);
  }

  /// <summary>One text file of the workspace.</summary>
  private static IResult ReadFile(WorkspaceUiHost host, string? path)
  {
    ArgumentNullException.ThrowIfNull(host);

    Result<string> read = host.Read(path);
    return read.IsSuccess
        ? Results.Ok(new FileResponse(read.Value))
        : Results.Json(new ErrorResponse(read.Error.Code, read.Error.Message),
            statusCode: StatusCodes.Status400BadRequest);
  }
}

/// <summary>What a rebuild answered.</summary>
/// <param name="Ok">Whether the compile succeeded.</param>
/// <param name="Message">The compiler's complaint, or null on success.</param>
internal sealed record RebuildResponse(bool Ok, string? Message);

/// <summary>One file's text.</summary>
/// <param name="Text">The file's contents.</param>
internal sealed record FileResponse(string Text);

/// <summary>One directory listing.</summary>
/// <param name="Entries">The entries, directories first.</param>
internal sealed record TreeResponse(IReadOnlyList<TreeEntry> Entries);

/// <summary>One entry in a directory listing.</summary>
/// <param name="Path">The path relative to the workspace root, with forward slashes.</param>
/// <param name="Name">The entry's own name.</param>
/// <param name="IsDirectory">Whether it is a directory.</param>
internal sealed record TreeEntry(string Path, string Name, bool IsDirectory);
