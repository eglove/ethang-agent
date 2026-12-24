namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The change summary section the model reads: one line per change, one row per
///     element, and a transient line when an element appeared and disappeared.</summary>
public class ChangeSummaryRendererTests
{
  private static readonly DateTimeOffset At = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

  private static LedgerElementRef El(string role, string title) => new(role, title, [0, 0, 10, 10], null);

  [Fact]
  public void NoEntries_RendersEmpty() => Assert.Equal("", ChangeSummaryRenderer.Render([]));

  [Fact]
  public void OneChange_RendersHeaderAndRows()
  {
    ChangeEntry entry = new(At, "w-1", 1, [El("Button", "OK")], [El("Text", "Saving...")], false);
    string text = ChangeSummaryRenderer.Render([entry]);
    Assert.Contains("changed since your last look (1 change):", text, StringComparison.Ordinal);
    Assert.Contains("w-1: 1 added, 1 removed", text, StringComparison.Ordinal);
    Assert.Contains("+ Button \"OK\"", text, StringComparison.Ordinal);
    Assert.Contains("- Text \"Saving...\"", text, StringComparison.Ordinal);
    Assert.DoesNotContain("transient", text, StringComparison.Ordinal);
  }

  [Fact]
  public void TransientEntry_SaysSo()
  {
    ChangeEntry entry = new(At, "w-2", 2, [], [El("Text", "Saving...")], true);
    string text = ChangeSummaryRenderer.Render([entry]);
    Assert.Contains("transient:", text, StringComparison.Ordinal);
  }
}
