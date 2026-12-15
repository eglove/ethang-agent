using System.Reflection;
using System.Runtime.Loader;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>The load context one compiled UI lives in.
///     <para>IT IS COLLECTIBLE, SO A REBUILD REPLACES THE UI INSTEAD OF STACKING IT.
///     Every reference resolves from the host's own context - this type returns null and the
///     default context answers - so Avalonia and the harness's seams are the single copies
///     the window is running, never a second load of them.</para></summary>
internal sealed class WorkspaceUiLoadContext : AssemblyLoadContext
{
  /// <summary>Creates the context a compiled UI is loaded into.</summary>
  public WorkspaceUiLoadContext() : base("WorkspaceUi", isCollectible: true)
  {
  }

  /// <inheritdoc />
  protected override Assembly? Load(AssemblyName assemblyName) => null;
}
