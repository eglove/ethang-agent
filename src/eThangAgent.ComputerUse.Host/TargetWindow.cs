using System.Text.Json;

namespace eThangAgent.ComputerUse.Host;

/// <summary>The window an input action is aimed at: the process it belongs to and the window
///     handle the caller pinned, or the app's first visible window when it pinned none.
///     Handle 0 means no window could be resolved, so the gate has only the pid to compare.</summary>
public sealed record WindowTarget(int Pid, nint Handle)
{
  /// <summary>The same target with a resolved handle, when the caller named no window.</summary>
  public WindowTarget WithHandle(nint handle) => Handle != 0 ? this : new WindowTarget(Pid, handle);
}

/// <summary>Resolves an app_ref from the wire to the window an input action is aimed at: the
///     pinned window_id when the ref names one, otherwise the app's first visible top-level
///     window, over the same window list the capture path resolves against. Input aimed at a
///     window is verified against THAT window, because an app with several windows can hold the
///     foreground with one of them while the action is aimed at another.</summary>
internal static class TargetWindowResolver
{
  /// <summary>The window the parameters aim at, or null when they name no window: a display
  ///     target has no window to verify, and input with no app_ref goes to whatever holds focus
  ///     by intent.</summary>
  internal static WindowTarget? Of(JsonElement? parameters) => Of(parameters, WindowFacts.TopLevelWindows);

  /// <summary>The same resolution over an injected window list, so the resolution is testable
  ///     without a live desktop.</summary>
  internal static WindowTarget? Of(JsonElement? parameters, Func<List<TopLevelWindow>> windows)
  {
    if (AppRefOf(parameters) is not { } appRef)
    {
      return null;
    }

    int? windowId = IntOf(appRef, "window_id");
    int? pid = IntOf(appRef, "pid");
    string? name = StrOf(appRef, "name");
    if (pid is null && name is null && windowId is null)
    {
      return null;
    }

    List<Candidate> candidates = [.. windows().Select(w => new Candidate(w.Handle, w.Pid, w.Title, null))];
    return AppRefResolver.TryResolve(candidates, pid ?? 0, name, null, windowId,
        out AppRefResolution resolution, out _)
      ? new WindowTarget(resolution.Pid, resolution.Window)
      : new WindowTarget(pid ?? 0, 0);
  }

  /// <summary>The app_ref object the parameters carry, or null when they carry none or name a
  ///     display: a display is not a window, so it has no window to verify.</summary>
  private static JsonElement? AppRefOf(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("app_ref", out JsonElement appRef)
      && appRef.ValueKind == JsonValueKind.Object && IntOf(appRef, "monitor") is null
        ? appRef
        : null;

  private static int? IntOf(JsonElement element, string name) =>
    element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
      && value.TryGetInt32(out int number) ? number : null;

  private static string? StrOf(JsonElement element, string name) =>
    element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
      && value.GetString() is { Length: > 0 } text ? text : null;
}
