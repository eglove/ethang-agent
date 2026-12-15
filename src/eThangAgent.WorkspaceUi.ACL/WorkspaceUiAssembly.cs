using Avalonia.Controls;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>One compiled workspace UI, loaded and ready to build its control.
///     <para>DISPOSING IT UNLOADS THE ASSEMBLY. The control it built holds types from that
///     assembly, so the caller drops the control first and disposes this second.</para>
///     </summary>
public sealed class WorkspaceUiAssembly : IDisposable
{
  private readonly WorkspaceUiLoadContext _context;
  private readonly Type _entry;
  private bool _disposed;

  internal WorkspaceUiAssembly(WorkspaceUiLoadContext context, Type entry)
  {
    _context = context;
    _entry = entry;
  }

  /// <summary>Builds the control the tab shows.</summary>
  /// <param name="context">The workspace's seams.</param>
  /// <returns>The control to place in the window.</returns>
  public Control Create(IWorkspaceUiContext context)
  {
    ArgumentNullException.ThrowIfNull(context);
    ObjectDisposedException.ThrowIf(_disposed, this);

    IWorkspaceUiEntry entry = (IWorkspaceUiEntry)Activator.CreateInstance(_entry)!;
    return entry.Create(context);
  }

  /// <inheritdoc />
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _context.Unload();
  }
}
