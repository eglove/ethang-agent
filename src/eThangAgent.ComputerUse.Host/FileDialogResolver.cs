using System.Text.Json;
using FlaUI.Core.AutomationElements;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Drives one native file dialog on the broker's behalf: finds the dialog window,
///     wraps it as an IFileDialogSurface, and hands it to FileDialogDriver. The observation
///     surface supplies the UIA session, so the dialog and the element walk share one
///     automation object.</summary>
public sealed class FileDialogResolver(Func<nint, AutomationElement?> dialogFor, Func<int> foregroundPid,
    Func<int, IReadOnlyList<nint>> windowsOfPid, Func<nint, string?> titleOf)
{
  /// <summary>Runs file_dialog against the app the parameters name, or the foreground app
  ///     when they name none.</summary>
  /// <param name="parameters">The wire parameters: app_ref, path, dialog_button.</param>
  /// <param name="pathExists">Whether a path is on disk.</param>
  /// <param name="wait">The wait between close checks.</param>
  internal BrokerResponse Run(JsonElement? parameters, Func<string, bool> pathExists, Action<TimeSpan> wait)
  {
    string? path = Str(parameters, "path");
    if (path is null)
    {
      return BrokerResponse.Fail("invalid_request", "file_dialog requires params.path (string): the absolute path to enter in the dialog.");
    }

    string dialogButton = Str(parameters, "dialog_button") ?? "open";
    int pid = RequestedPid(parameters);

    // The whole enumeration travels, owned windows included: the dialog being looked for is
    // often owned by a helper process of the app rather than by the app itself, so filtering
    // to the app's own pid here would drop it before the search could match it by ownership.
    // The refusal still lists only the app's own windows, which is what it is describing.
    List<FileDialogCandidate> windows = WindowFacts.TopLevelWindows();
    IReadOnlyList<FileDialogCandidate> dialogs = FileDialogDriver.DialogsFor(windows, pid);
    if (dialogs.Count == 0)
    {
      return FileDialogDriver.NoDialog(pid, [.. windows.Where(w => pid <= 0 || w.Pid == pid)]);
    }

    FileDialogCandidate dialog = dialogs[0];
    if (dialogFor(dialog.Handle) is not { } element)
    {
      return FileDialogDriver.DialogNotAutomable(dialog.Title);
    }

    UiaFileDialogSurface surface = new(element, dialog.Title, foregroundPid, windowsOfPid, titleOf);
    return FileDialogDriver.Drive(surface, path, dialogButton, pathExists, wait);
  }

  /// <summary>The pid the parameters name, or -1 for the foreground app.</summary>
  private static int RequestedPid(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("app_ref", out JsonElement appRef) && appRef.ValueKind == JsonValueKind.Object
      && appRef.TryGetProperty("pid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number
      && pidEl.TryGetInt32(out int pid)
        ? pid
        : -1;

  private static string? Str(JsonElement? parameters, string name) =>
    parameters is { } p && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String
      ? el.GetString()
      : null;
}
