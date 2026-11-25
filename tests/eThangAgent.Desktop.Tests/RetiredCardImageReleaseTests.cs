using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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

/// <summary>A card that stays in the grid after its session is torn down is still RENDERED, so
///     the teardown must not leave it holding a bitmap it has already disposed.
///     <para>THE DEFECT THIS PINS: `/new` retires the agent it supersedes but keeps its card as
///     a finished record. The teardown released every decoded image by disposing the bitmap
///     while the entry still referenced it, and the next layout pass touched the disposed
///     bitmap from Image.MeasureOverride - an unhandled ObjectDisposedException on the UI
///     thread, which terminates the process. Starting a new agent crashed the app.</para>
///     <para>THE ASSERTION IS THAT A LAYOUT PASS AFTER TEARDOWN COMPLETES: a card rendering a
///     bitmap it no longer owns throws there, and nothing else in the suite reaches that
///     pass.</para></summary>
[Trait("Category", "Process")]
public class RetiredCardImageReleaseTests
{
  /// <summary>A 1x1 PNG: the smallest payload that decodes into a real bitmap.</summary>
  private const string OnePixelPng =
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

  /// <summary>The reported path: an agent whose transcript holds a screenshot, then `/new`.
  ///     The superseded card keeps its image entry, and the window keeps rendering it.</summary>
  [AvaloniaFact]
  public async Task SlashNew_WithAnImageInTheRetiredCard_KeepsRendering()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync().ConfigureAwait(true);
    Window window = new()
    {
      Width = 1200,
      Height = 800,
      Content = new WorkspaceTabView { DataContext = tab },
    };
    window.Show();
    Pump();

    AgentSessionViewModel session = tab.Cells[0].ViewModel;
    AddScreenshot(session);
    Pump();

    await session.SubmitAsync("/new take it from here").ConfigureAwait(true);
    Pump();

    // The record survives: the card still shows the turn that ran.
    Assert.Contains(session.Transcript.Entries, e => e is ToolResultEntry);
    // A resize forces a fresh measure pass over every realized card, the retired one included.
    window.Width = 900;
    Pump();
    Assert.Equal(2, tab.Cells.Count);
    window.Close();
  }

  /// <summary>The same card released directly, with no shell: the release must unbind the
  ///     bitmap before disposing it, and must not clear what the card renders.</summary>
  [AvaloniaFact]
  public async Task A_Retired_Card_Still_Renders_After_Its_Session_Shuts_Down()
  {
    AgentTabViewModel tab = TestFixtures.CreateTab(marshalToUIThread: true);
    Window window = new()
    {
      Width = 1200,
      Height = 800,
      Content = new WorkspaceTabView { DataContext = tab },
    };
    window.Show();
    Pump();

    AgentCellViewModel cell = tab.Cells[0];
    AgentSessionViewModel session = cell.ViewModel;
    AddScreenshot(session);
    Pump();

    tab.RetireCell(cell);
    await session.ShutdownAsync().ConfigureAwait(true);
    Pump();

    window.Width = 900;
    Pump();

    Assert.Contains(session.Transcript.Entries, e => e is ToolResultEntry);
    window.Close();
  }

  /// <summary>Lands one tool result carrying a decoded screenshot, the way the computer tool
  ///     does.</summary>
  private static void AddScreenshot(AgentSessionViewModel session)
  {
    // The transcript owns this payload and releases it at teardown.
#pragma warning disable CA2000 // Named decision: the transcript is the owner, not this test.
    TranscriptImage image = new(Convert.FromBase64String(OnePixelPng));
#pragma warning restore CA2000
    session.Transcript.AddToolResult("computer", "shot", "state", isError: false, title: "t",
        images: [image]);
  }

  /// <summary>Runs the dispatcher and the layout passes it triggers, the way a frame does.</summary>
  private static void Pump()
  {
    for (int i = 0; i < 4; i++)
    {
      Dispatcher.UIThread.RunJobs();
    }
  }

  /// <summary>The shell under test plus the one session it creates, faked at the factory seam
  ///     so a test needs no host process.</summary>
  private sealed class Shell
  {
    public FakeRootTurnChannel Host { get; } = new(["ok"], holdOpen: false);

    public MainViewModel ViewModel { get; }

    public Shell()
    {
      ViewModel = new MainViewModel((root, provider) =>
          Task.FromResult(Result.Success(Session(root, provider))));
    }

    public Task<AgentTabViewModel> OpenAsync()
      => ViewModel.OpenAgentAsync(@"C:\work\alpha", "openrouter").ContinueWith(
          t => t.Result.Value!, TaskScheduler.Default);

    private AgentSession Session(string root, string provider)
    {
      IServiceCollection registrations = new ServiceCollection()
          .AddSingleton<IAgentStore>(new TestFixtures.StubStore())
          .AddSingleton<IRootTurnChannel>(Host);
      return new AgentSession(
          registrations.BuildServiceProvider(),
          AgentId.NewId(),
          new Conversation(),
          Handler: null!,
          Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
          Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
          WorkspaceRoot: root,
          ProviderName: provider,
          Inbox: new BoundedAgentMailbox(),
          ChildRuntime: new TestFixtures.StubAgentRuntime(),
          Preferences: null);
    }
  }
}
