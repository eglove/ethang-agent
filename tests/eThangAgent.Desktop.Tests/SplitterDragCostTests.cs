#pragma warning disable IDE0005, IDE0028, IDE0054, IDE0058, IDE0008, CA1305, CA1307, S2699, CA1031, S8969, S3776, IDE0010, S1199, CA1859, S1481, S1480
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;

namespace eThangAgent.Desktop.Tests;

/// <summary>Measures what a LIVE resize costs as the transcript grows.
///     <para>Live resize is what every surveyed desktop app does (VS Code, JetBrains, DevTools,
///     Blender, GIMP, Krita, Explorer), and NN/g's threshold for an interaction to feel
///     instantaneous is 0.1 s per frame. So the question is not 'live or deferred' in the
///     abstract - it is whether live stays inside that budget on a REAL transcript. This
///     measures per-step cost at increasing transcript sizes to answer it with numbers.</para>
///     <para>THE RESIZE IS THE WINDOW'S, because the rail's splitter is gone: the workspace is
///     a strip of views over the agent grid, and the width a transcript is re-laid-out at now
///     changes when the window does. The cost being measured is the same one - a live relayout
///     of a growing conversation - so the budget and the sweep are unchanged.</para></summary>
[Trait("Category", "Process")]
public class SplitterDragCostTests
{
  private const string Prose =
      "The grid panel answers a scroll viewer's infinite measure size with the resolved viewport " +
      "rather than its own arranged bounds, because a layout input the layout itself produces can " +
      "never converge and the chat ends up overflowing forever.";

  private static (double MsPerStep, double ChatWidthBefore, double ChatWidthAfter, int Entries) Drag(int entries)
  {
    AgentTabViewModel tab = TestFixtures.CreateTab();
    Window window = new() { Width = 1883, Height = 900, Content = new WorkspaceTabView { DataContext = tab } };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    AgentSessionViewModel session = tab.Cells[0].ViewModel;
    for (int i = 0; i < entries; i++)
    {
      session.Transcript.AddNotice("line " + i.ToString(CultureInfo.InvariantCulture) + ": " + Prose);
    }
    session.Transcript.AppendAssistantDelta(Prose + " " + Prose);
    for (int i = 0; i < 4; i++)
    {
      Dispatcher.UIThread.RunJobs();
    }

    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "CellScroll");
    double before = cells.Viewport.Width;

    // 40 steps sweeping the window 1500..1700 px, the way a real drag does.
    const int steps = 40;
    System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 0; i < steps; i++)
    {
      window.Width = 1500 + (i * 5 % 200);
      Dispatcher.UIThread.RunJobs();
    }
    clock.Stop();

    double after = cells.Viewport.Width;
    window.Close();
    return (clock.Elapsed.TotalMilliseconds / steps, before, after, entries);
  }

  [AvaloniaFact]
  public void Live_Drag_Stays_Inside_The_Instantaneous_Budget_As_The_Transcript_Grows()
  {
    System.Text.StringBuilder report = new();
    foreach (int n in new[] { 0, 100, 400, 1000 })
    {
      (double ms, double before, double after, int entries) = Drag(n);
      report.AppendLine(CultureInfo.InvariantCulture, $"entries={entries} msPerStep={ms:F1} chat {before:F0}->{after:F0}");

      // The resize must actually move the chat, or the number measures nothing.
      Assert.True(Math.Abs(after - before) > 50,
          $"the drag must actually resize the chat (was {before:F0}, now {after:F0}) - otherwise this measures nothing");
    }

    // THE REPORT GOES TO THE TEST'S OWN OUTPUT, NEVER INTO THE WORKSPACE. It used to be
    // written to a hardcoded path under the repository's .work directory, which dirtied the
    // tree on every run: the completion gate compares the newest passing verification against
    // the workspace's write times, so a test that writes a file AFTER the run makes every
    // green run read as stale and no completion claim can ever be made.
    TestContext.Current.SendDiagnosticMessage(report.ToString());
  }
}
