using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using eThangAgent.Windows.ACL;

namespace eThangAgent.Desktop.Tests;

/// <summary>A workspace's name is owned across processes by a mutex, and the message that
///     raises the owning window travels on a pipe. An owner running with a security context
///     this process cannot reach answers neither, and the launch must read that as 'not mine'
///     rather than as a fault: the fault ends the process before any window exists, so the
///     launch produces no window and no message.</summary>
/// <remarks>The gate owns a named pipe, so these run in the process tier.</remarks>
[Trait("Category", "Process")]
public sealed class SingleInstanceGateTests
{
  [Fact]
  public void TrySignal_ReportsNoAnswerWhenTheOwnerRefusesAccess()
  {
    string name = SingleInstanceGate.NameFor(UniqueRoot());
    using NamedPipeServerStream owner = DenyingPipe(SingleInstanceGate.PipeNameFor(name));

    bool answered = SingleInstanceGate.TrySignal(name, "payload", TimeSpan.FromMilliseconds(500));

    Assert.False(answered);
  }

  [Fact]
  public void TryAcquire_ReturnsNullWhenTheOwnerRefusesAccess()
  {
    string name = SingleInstanceGate.NameFor(UniqueRoot());
    using Mutex owner = DenyingMutex(name);

    SingleInstanceGate? gate = SingleInstanceGate.TryAcquire(name);

    Assert.Null(gate);
  }

  [Fact]
  public void Resolve_ForAWorkspaceOwnedByAnUnreachableProcess_StartsTheApp()
  {
    string root = UniqueRoot();
    using NamedPipeServerStream owner = DenyingPipe(
        SingleInstanceGate.PipeNameFor(SingleInstanceGate.NameFor(root)));

    LaunchHandoffResult result = LaunchHandoff.Resolve(root);

    Assert.False(result.IsHandedOff);
    Assert.Equal(0, result.ExitCode);
  }

  /// <summary>A pipe carrying the gate's name that the current user may not write to.</summary>
  private static NamedPipeServerStream DenyingPipe(string pipeName)
  {
    PipeSecurity security = new();
    security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!,
        PipeAccessRights.FullControl, AccessControlType.Deny));
    return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
  }

  /// <summary>A mutex carrying the gate's name that the current user may not open.</summary>
  private static Mutex DenyingMutex(string name)
  {
    MutexSecurity security = new();
    security.AddAccessRule(new MutexAccessRule(WindowsIdentity.GetCurrent().User!,
        MutexRights.FullControl, AccessControlType.Deny));
    return MutexAcl.Create(initiallyOwned: false, name, out _, security);
  }

  private static string UniqueRoot() =>
      "C:\\work\\" + Guid.NewGuid().ToString("N");
}
