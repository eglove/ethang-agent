using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The main window's Escape-x2 stop gesture: two fresh Escape presses inside the
///     window stop the selected tab's running turn, while a single press, a slow second
///     press, auto-repeat, and a press consumed by the close-workspace confirmation do not.
///     The process-tier window path runs headless, where no OS keyboard hook is installed.</summary>
[Trait("Category", "Process")]
public class EscapeCancelWindowTests
{
  private sealed class Clock
  {
    public long Now { get; set; }
  }

  private sealed record Fixture(MainWindow Window, MainViewModel Vm, AgentSessionViewModel Agent, Clock Time);

  [AvaloniaFact]
  public async Task SingleEscape_DoesNotStopTheRunningTurn()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    TapEscape(fixture);
    Assert.False(WasStopped(fixture.Agent));
    Close(fixture);
  }

  [AvaloniaFact]
  public async Task DoubleEscape_InsideWindow_StopsTheRunningTurn()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    TapEscape(fixture);
    fixture.Time.Now = 500;
    TapEscape(fixture);
    Assert.True(WasStopped(fixture.Agent));
    Close(fixture);
  }

  [AvaloniaFact]
  public async Task DoubleEscape_OutsideWindow_DoesNotStop()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    TapEscape(fixture);
    fixture.Time.Now = 1001;
    TapEscape(fixture);
    Assert.False(WasStopped(fixture.Agent));
    Close(fixture);
  }

  [AvaloniaFact]
  public async Task HeldEscape_AutoRepeat_DoesNotStop_AndAFreshPressAfterReleaseDoes()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    fixture.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Dispatcher.UIThread.RunJobs();
    fixture.Time.Now = 100;
    fixture.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Dispatcher.UIThread.RunJobs();
    Assert.False(WasStopped(fixture.Agent), "auto-repeat must not count as a second press");

    fixture.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Dispatcher.UIThread.RunJobs();
    fixture.Time.Now = 200;
    TapEscape(fixture);
    Assert.True(WasStopped(fixture.Agent));
    Close(fixture);
  }

  [AvaloniaFact]
  public async Task Escape_ClosingTheConfirmation_ClearsThePendingPress()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    TapEscape(fixture);

    fixture.Vm.RequestCloseWorkspaceCommand.Execute(null);
    Dispatcher.UIThread.RunJobs();
    Border overlay = fixture.Window.GetControl<Border>("CloseWorkspaceConfirmOverlay");
    Assert.True(overlay.IsVisible);

    fixture.Time.Now = 100;
    TapEscape(fixture);
    Assert.False(overlay.IsVisible, "Escape must dismiss the confirmation");

    fixture.Time.Now = 200;
    TapEscape(fixture);
    Assert.False(WasStopped(fixture.Agent), "the press that closed the confirmation must not pair with the next one");
    fixture.Time.Now = 300;
    TapEscape(fixture);
    Assert.True(WasStopped(fixture.Agent), "a fresh double-Escape after the confirmation closed must still stop the turn");
    Close(fixture);
  }

  [AvaloniaFact]
  public async Task GlobalDoubleEscape_PostedFromTheHook_StopsTheTurn()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    fixture.Window.OnGlobalEscapeDouble();
    Dispatcher.UIThread.RunJobs();
    Assert.True(WasStopped(fixture.Agent));
    Close(fixture);
  }

  [AvaloniaFact]
  public async Task GlobalDoubleEscape_WhileConfirmationOpen_IsIgnored()
  {
    Fixture fixture = await ShowBusyAsync().ConfigureAwait(true);
    fixture.Vm.RequestCloseWorkspaceCommand.Execute(null);
    Dispatcher.UIThread.RunJobs();

    fixture.Window.OnGlobalEscapeDouble();
    Dispatcher.UIThread.RunJobs();

    Assert.False(WasStopped(fixture.Agent));
    Assert.True(fixture.Window.GetControl<Border>("CloseWorkspaceConfirmOverlay").IsVisible);
    Close(fixture);
  }

  [AvaloniaFact]
  public void HeadlessWindow_DoesNotInstallAGlobalKeyboardHook()
  {
    MainWindow window = new();
    window.Show();
    Dispatcher.UIThread.RunJobs();
    Assert.False(window.GlobalEscapeHookInstalled);
    window.Close();
  }

  private static async Task<Fixture> ShowBusyAsync()
  {
    Clock clock = new();
    MainViewModel vm = new(CreateSession, new MainViewModelOptions { WorkspaceRoot = @"C:\work\alpha" });
    MainWindow window = new(vm, () => clock.Now);
    window.Show();
    Dispatcher.UIThread.RunJobs();
    Assert.False(window.GlobalEscapeHookInstalled, "headless hosts must not install an OS keyboard hook");

    _ = await vm.OpenAgentInWorkspaceAsync().ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();
    AgentTabViewModel tab = Assert.Single(vm.Tabs);
    AgentCellViewModel cell = Assert.Single(tab.Cells);
    cell.ViewModel.IsBusy = true;

    Button focus = window.GetControl<Button>("CloseWorkspaceMenuItem");
    Assert.True(focus.Focus(), "the window needs a focused control for key input");
    Dispatcher.UIThread.RunJobs();
    return new Fixture(window, vm, cell.ViewModel, clock);
  }

  private static Task<Result<AgentSession>> CreateSession(string root, string provider)
      => Task.FromResult(Result.Success(Session(root)));

  private static AgentSession Session(string root)
      => new(new ServiceCollection().BuildServiceProvider(), AgentId.NewId(), new Conversation(),
          Handler: null!,
          Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
          Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
          WorkspaceRoot: root,
          ProviderName: Providers.OpenRouter,
          Inbox: new BoundedAgentMailbox(),
          ChildRuntime: new TestFixtures.StubAgentRuntime());

  private static void TapEscape(Fixture fixture)
  {
    fixture.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    fixture.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Dispatcher.UIThread.RunJobs();
  }

  private static bool WasStopped(AgentSessionViewModel session)
      => session.Transcript.Entries.Any(e =>
          e is NoticeEntry notice && notice.Text.Contains("No active turn to stop.", StringComparison.Ordinal));

  private static void Close(Fixture fixture)
  {
    fixture.Window.Close();
    Dispatcher.UIThread.RunJobs();
  }
}
