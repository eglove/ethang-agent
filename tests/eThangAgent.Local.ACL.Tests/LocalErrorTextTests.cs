#pragma warning disable JSON002 // the JSON literals ARE the wire fixtures under test

namespace eThangAgent.Local.ACL.Tests;

/// <summary>A local server's refusals arrive in more than one shape, and the text is what the
///     user acts on, so it is read from whichever shape the body uses rather than dropped.
///     <para>A BODY THAT NAMES NOTHING IS AN EMPTY STRING, never the raw body: the failure
///     message already carries the status, and quoting a whole HTML error page into it would
///     bury the one fact that matters.</para></summary>
public class LocalErrorTextTests
{
  [Fact]
  public void TheOpenAiErrorEnvelope_IsRead()
      => Assert.Equal("no model loaded",
          LocalErrorText.Of("{ \"error\": { \"message\": \"no model loaded\" } }"));

  [Fact]
  public void ATopLevelErrorString_IsRead()
      => Assert.Equal("model not found", LocalErrorText.Of("{ \"error\": \"model not found\" }"));

  [Fact]
  public void ABodyThatIsNotJson_IsEmptyRatherThanTheRawBody()
      => Assert.Equal(string.Empty, LocalErrorText.Of("<html>bad gateway</html>"));

  [Fact]
  public void AnEmptyBody_IsEmpty()
      => Assert.Equal(string.Empty, LocalErrorText.Of(string.Empty));

  [Fact]
  public void AJsonBodyThatNamesNoError_IsEmpty()
      => Assert.Equal(string.Empty, LocalErrorText.Of("{ \"data\": [] }"));
}
