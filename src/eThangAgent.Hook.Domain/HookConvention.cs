namespace eThangAgent.HookDomain;

/// <summary>Where a workspace keeps its hooks, and what the harness looks for there.
///     <para>A hook is a C# script whose file stem names the hook point: .ethang/hooks/end-turn.cs
///     runs when a root turn settles. A directory without hooks is not a hook workspace,
///     so a workspace that never authored hooks is never touched.</para>
///     <para>.ethang is the workspace's harness-facing directory. What it holds is
///     authored content that belongs to the project - versioned with it and reviewed with it -
///     and hooks are the second thing the harness reads out of it (after .ethang/ui).</para></summary>
public static class HookConvention
{
  /// <summary>The workspace-level directory harness-facing content lives in.</summary>
  public const string RootDirectoryName = ".ethang";

  /// <summary>The directory inside it that holds hook scripts.</summary>
  public const string HookDirectoryName = "hooks";

  /// <summary>A hook script's presence declares the hook. Every other source file in the
  ///     directory is compiled with it.</summary>
  public const string Extension = ".cs";

  /// <summary>The hooks' source directory, relative to the workspace root.</summary>
  public static string RelativeDirectory =>
      Path.Combine(RootDirectoryName, HookDirectoryName);
}
