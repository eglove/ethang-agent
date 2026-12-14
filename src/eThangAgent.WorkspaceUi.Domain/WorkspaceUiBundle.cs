namespace eThangAgent.WorkspaceUiDomain;

/// <summary>One compiled workspace UI: the module the browser runs, and the stylesheet it
///     carries when its source imported one.</summary>
/// <param name="JavaScript">The compiled ES module.</param>
/// <param name="Css">The compiled stylesheet, or null when the source imported no CSS.</param>
public sealed record WorkspaceUiBundle(string JavaScript, string? Css);
