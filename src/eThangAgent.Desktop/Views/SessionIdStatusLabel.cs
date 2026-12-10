using Lucide.Avalonia;

namespace eThangAgent.Desktop.Views;

/// <summary>The status-bar session-id button's label contract: "Sess. Id" beside a copy
///     icon at rest, the same label with a check icon while a copy just succeeded.
///     Shared by the view and its tests so the icons exist in exactly one place.</summary>
internal static class SessionIdStatusLabel
{
  public const string Label = "Sess. Id";
  public const LucideIconKind CopyIcon = LucideIconKind.Copy;
  public const LucideIconKind SuccessIcon = LucideIconKind.Check;
}
