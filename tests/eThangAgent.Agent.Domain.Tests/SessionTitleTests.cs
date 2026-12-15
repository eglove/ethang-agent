namespace eThangAgent.AgentDomain.Tests;

/// <summary>The session title a prompt produces: the first line of text the user sent,
///     its whitespace collapsed, cut inside a sixty-character budget. A prompt with no text
///     produces no title, so the catalog shows its own placeholder rather than an empty name.</summary>
public class SessionTitleTests
{
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   \t\n  ")]
  public void APromptWithNoText_ProducesNoTitle(string? prompt)
      => Assert.Null(SessionTitle.FromPrompt(prompt));

  [Fact]
  public void AShortPrompt_IsItsOwnTitle()
      => Assert.Equal("Fix the flaky resume test", SessionTitle.FromPrompt("Fix the flaky resume test"));

  [Fact]
  public void TheTitleIsTheFirstLineCarryingText()
      => Assert.Equal("first line", SessionTitle.FromPrompt("\n\n  first line  \nsecond line"));

  [Fact]
  public void RunsOfWhitespace_CollapseToASingleSpace()
      => Assert.Equal("hello world", SessionTitle.FromPrompt("  hello\t\t  world  "));

  [Fact]
  public void APromptAtTheBudget_IsKeptWhole()
  {
    string prompt = new('a', SessionTitle.MaxLength);

    Assert.Equal(prompt, SessionTitle.FromPrompt(prompt));
  }

  [Fact]
  public void APromptPastTheBudget_CutsAtTheLastWordBoundary_AndMarksTheCut()
  {
    string prompt = new string('a', 30) + " " + new string('b', 40);

    string? title = SessionTitle.FromPrompt(prompt);

    Assert.Equal(new string('a', 30) + "…", title);
  }

  [Fact]
  public void APromptWithNoBoundaryInTheBudget_CutsHard_AndMarksTheCut()
  {
    string prompt = new('x', SessionTitle.MaxLength + 40);

    string? title = SessionTitle.FromPrompt(prompt);

    Assert.Equal(new string('x', SessionTitle.MaxLength) + "…", title);
  }
}
