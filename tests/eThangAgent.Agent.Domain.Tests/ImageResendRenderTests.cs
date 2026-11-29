using eThangAgent.ConversationDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The resend decision (<see cref="ImageResendPlan"/>) has three consumers: the wire
///     encoder, the context_edit listing, and every renderer that describes a message list as
///     text. Each check here pins the two facts the wire suite pins: an image from an earlier
///     turn renders as the marker rather than as a picture, and an image from the current turn
///     still renders as one.
///     <para>WHY THE RENDERERS NEED THIS. A render is not the request path, so a rule that lived
///     only in the wire encoder would leave every text render describing pictures the request no
///     longer carries. They agree because they consult one plan, not because two implementations
///     were kept in step.</para></summary>
public class ImageResendRenderTests
{
  private static readonly DateTimeOffset T = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

  private const string StoredPath = @"C:\images\ethang-agent\shot.png";

  private static Message Tool(string text, params MessagePart[] parts) =>
      new(Role.Tool, text, T, ToolCallId: "c1", Parts: parts);

  private static Message User(string text, params MessagePart[] parts) =>
      new(Role.User, text, T, Parts: parts.Length == 0 ? null : parts);

  // --- An earlier turn's image: the marker, not the picture ---

  [Fact]
  public void PartRenders_ImageFromAnEarlierTurn_BecomesTheNotResentMarker()
  {
    Message older = Tool("computer: observe", new MessagePart.ImagePart("image/png", "b2xkZXI="));
    Message current = User("carry on");

    IReadOnlyList<PartRender> renders = PartRenders.Of(older.Parts!,
        ImageResendPlan.For([older, current]), 0);

    // Withheld projects as TEXT, never as an image carrying a payload: the render vocabulary
    // has no way to carry a picture the wire is not sending.
    Assert.Null(renders[0].ImageBase64);
    Assert.Null(renders[0].ImageMediaType);
    Assert.Contains("[image not re-sent: image/png, 5 bytes", renders[0].Text, StringComparison.Ordinal);
  }

  // --- The current turn's image: still a picture ---

  [Fact]
  public void PartRenders_ImageFromTheCurrentTurn_KeepsItsPictureMarker()
  {
    Message ask = User("take a screenshot");
    Message shot = Tool("computer: observe", new MessagePart.ImagePart("image/png", "aGVsbG8="));

    IReadOnlyList<PartRender> renders = PartRenders.Of(shot.Parts!,
        ImageResendPlan.For([ask, shot]), 1);

    // Sent: the render keeps the payload, and the shared renderer spells the marker.
    PartRender render = Assert.Single(renders);
    Assert.Equal("image/png", render.ImageMediaType);
    Assert.Equal("aGVsbG8=", render.ImageBase64);
    Assert.Null(render.Text);
  }

  /// <summary>THE DISCRIMINATING CASE: an image sits BETWEEN two user messages, so the answer
  ///     depends on WHICH user message begins the turn. The last one does, so the picture is from
  ///     an earlier turn and is withheld; a renderer that picked any other boundary would send it.
  ///     <para>Without a case shaped like this the checks would pass under a wrong boundary too -
  ///     they would be describing the marker, not the decision.</para></summary>
  [Fact]
  public void PartRenders_ImageBetweenTwoUserMessages_IsWithheld()
  {
    Message first = User("first turn");
    Message shot = Tool("computer: observe", new MessagePart.ImagePart("image/png", "aGVsbG8="));
    Message second = User("second turn");

    IReadOnlyList<PartRender> renders = PartRenders.Of(shot.Parts!,
        ImageResendPlan.For([first, shot, second]), 1);

    Assert.Contains("[image not re-sent: image/png, 5 bytes", renders[0].Text, StringComparison.Ordinal);
    Assert.Null(renders[0].ImageBase64);
  }

  // --- A stored reference is a pointer at every renderer ---

  [Fact]
  public void PartRenders_StoredReferenceOnTheCurrentTurn_StillNamesItsPath()
  {
    Message ask = User("carry on");
    Message shot = Tool("computer: observe", new MessagePart.ImageReferencePart(StoredPath, "image/png"));

    IReadOnlyList<PartRender> renders = PartRenders.Of(shot.Parts!,
        ImageResendPlan.For([ask, shot]), 1);

    // A stored image carries its PATH, not a payload: the shared renderer turns that into
    // '[image: mediaType, path]', which is what lets the model re-fetch it with read_image.
    PartRender render = Assert.Single(renders);
    Assert.Equal(StoredPath, render.ImagePath);
    Assert.Null(render.ImageBase64);
    Assert.Equal(ImagePartMarker.MarkerForStored("image/png", StoredPath),
        ImagePartMarker.MarkerForStored(render.ImageMediaType!, render.ImagePath!));
  }
}
