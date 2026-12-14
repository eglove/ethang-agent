using eThangAgent.SharedKernel;

namespace eThangAgent.WorkspaceUiDomain;

/// <summary>Compiles a workspace UI's source into the module a browser runs.</summary>
public interface IWorkspaceUiBuilder
{
  /// <summary>Compiles one UI.</summary>
  /// <param name="source">The UI to compile.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The compiled bundle, or the compiler's own complaint.</returns>
  Task<Result<WorkspaceUiBundle>> BuildAsync(WorkspaceUiSource source,
      CancellationToken ct = default);
}
