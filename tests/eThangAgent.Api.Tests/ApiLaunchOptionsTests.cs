namespace eThangAgent.Api.Tests;

/// <summary>The launch's argument contract: a token the server does not understand is a named
///     failure, never a silently ignored flag. A caller that typed the wrong switch must learn
///     that the server did not honour it.</summary>
public class ApiLaunchOptionsTests
{
  [Fact]
  public void Parse_WithNoArguments_NamesNothing()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse([]);

    Assert.True(parsed.IsSuccess);
    Assert.Null(parsed.Value.Port);
    Assert.Null(parsed.Value.DatabasePath);
    Assert.Null(parsed.Value.Token);
  }

  [Fact]
  public void Parse_ReadsThePortAndTheDatabase()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(
        ["--port", "9001", "--database", @"C:\tmp\app.db"]);

    Assert.True(parsed.IsSuccess);
    Assert.Equal(9001, parsed.Value.Port);
    Assert.Equal(@"C:\tmp\app.db", parsed.Value.DatabasePath);
    Assert.Null(parsed.Value.Token);
  }

  [Fact]
  public void Parse_ReadsTheToken()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(["--token", "s3cret"]);

    Assert.True(parsed.IsSuccess);
    Assert.Equal("s3cret", parsed.Value.Token);
  }

  [Fact]
  public void Parse_RefusesAnUnknownArgument()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(["--nope", "x"]);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("UnknownArgument", parsed.Error.Code);
  }

  /// <summary>A launch that names a workspace serves that workspace's own UI.</summary>
  [Fact]
  public void Parse_ReadsTheWorkspace()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(["--workspace", @"C:\work"]);

    Assert.True(parsed.IsSuccess);
    Assert.Equal(@"C:\work", parsed.Value.WorkspaceRoot);
  }

  /// <summary>Port 0 asks the operating system to pick a free port, which is how a launcher
  ///     starts a server for its own use.</summary>
  [Fact]
  public void Parse_AcceptsPortZero()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(["--port", "0"]);

    Assert.True(parsed.IsSuccess);
    Assert.Equal(0, parsed.Value.Port);
  }

  [Fact]
  public void Parse_RefusesAPortThatIsNotANumber()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(["--port", "http"]);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidPortValue", parsed.Error.Code);
  }

  [Fact]
  public void Parse_RefusesASwitchWithNoValue()
  {
    Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(["--port"]);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("MissingPortValue", parsed.Error.Code);
  }
}
