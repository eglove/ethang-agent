namespace eThangAgent.WorkspaceUiDomain;

/// <summary>Where a workspace keeps its own UI, and what the harness looks for there.
///     <para>THE DIRECTORY IS THE WHOLE OF THE DECLARATION. A workspace carries a UI when
///     <c>.ethang/ui/Main.cs</c> exists and carries none otherwise, so a workspace that never
///     authored one is never touched and nothing has to be switched on or off.</para>
///     <para><c>.ethang</c> is the workspace's harness-facing directory. What it holds is
///     authored content that belongs to the project - versioned with it and reviewed with it -
///     and the UI is the only thing the harness reads out of it.</para></summary>
public static class WorkspaceUiConvention
{
  /// <summary>The workspace-level directory harness-facing content lives in.</summary>
  public const string RootDirectoryName = ".ethang";

  /// <summary>The directory inside it that holds the UI's source.</summary>
  public const string UiDirectoryName = "ui";

  /// <summary>The file whose presence declares the UI. Every other source file in the
  ///     directory is compiled with it.</summary>
  public const string EntryFileName = "Main.cs";

  /// <summary>The UI's source directory, relative to the workspace root.</summary>
  public static string RelativeDirectory =>
      Path.Combine(RootDirectoryName, UiDirectoryName);
}
