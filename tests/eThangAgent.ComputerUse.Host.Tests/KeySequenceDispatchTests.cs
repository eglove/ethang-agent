using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>key_sequence presses literal text one character at a time through the same
///     virtual-key chord path press_key uses, because a surface that reads key codes drops
///     injected unicode text. The whole sequence expands before anything is pressed, so a
///     character the active layout cannot produce refuses the call with nothing dispatched,
///     and the receipt counts the chords that landed.</summary>
public class KeySequenceDispatchTests
{
  private const int Pid = 4242;

  private static JsonElement Params(string text) =>
      JsonSerializer.SerializeToElement(new { text, app_ref = new { pid = Pid } });

  private static InputDispatch Dispatch(List<KeyChord> sent, List<int> pauses, bool chordSucceeds = true) =>
      new(new InputDispatchServices(
          () => Pid,
          new InputHooks(SendChord: chord =>
          {
            sent.Add(chord);
            return chordSucceeds;
          }),
          DoubleBacked: true,
          Pause: pauses.Add));

  /// <summary>One chord per character: a lowercase letter presses its key with no modifier,
  ///     an uppercase letter carries the shift the layout needs, and the receipt counts the
  ///     chords that landed.</summary>
  [Fact]
  public void KeySequence_PressesOneChordPerCharacter_AndReportsTheCount()
  {
    List<KeyChord> sent = [];
    List<int> pauses = [];
    InputDispatch dispatch = Dispatch(sent, pauses);

    BrokerResponse reply = dispatch.Dispatch("key_sequence", Params("aB"));

    Assert.Null(reply.Error);
    Assert.Equal(2, sent.Count);
    Assert.Equal((ushort)0x41, sent[0].KeyCode);
    Assert.Equal(KeyModifiers.None, sent[0].Modifiers);
    Assert.Equal((ushort)0x42, sent[1].KeyCode);
    Assert.Equal(KeyModifiers.Shift, sent[1].Modifiers);
    Assert.Equal(2, dispatch.SendInputCalls);
    string receipt = reply.Result?.GetRawText() ?? string.Empty;
    Assert.Contains("\"action_sent\":true", receipt, StringComparison.Ordinal);
    Assert.Contains("2 key chords dispatched", receipt, StringComparison.Ordinal);
  }

  /// <summary>A newline in the text is the Return key, so a multi-line command arrives as the
  ///     keys a person would press rather than as a character the layout cannot produce.</summary>
  [Fact]
  public void KeySequence_NewlineInTheText_PressesReturn()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = Dispatch(sent, []);

    _ = dispatch.Dispatch("key_sequence", Params("a\nb"));

    Assert.Equal(3, sent.Count);
    Assert.Equal((ushort)0x0D, sent[1].KeyCode);
    Assert.Equal(KeyModifiers.None, sent[1].Modifiers);
  }

  /// <summary>The pause sits between chords and never after the last one: the target's input
  ///     queue gets its gap, and the call does not pay a pause it has nothing to separate.</summary>
  [Fact]
  public void KeySequence_PausesBetweenChords_AndNotAfterTheLast()
  {
    List<KeyChord> sent = [];
    List<int> pauses = [];
    InputDispatch dispatch = Dispatch(sent, pauses);

    _ = dispatch.Dispatch("key_sequence", Params("abc"));

    Assert.Equal(3, sent.Count);
    Assert.Equal(2, pauses.Count);
  }

  /// <summary>A character the active layout cannot produce refuses the whole call before the
  ///     first chord is pressed, naming the character and its position: a partial sequence
  ///     would leave the target holding half a command.</summary>
  [Fact]
  public void KeySequence_WithACharacterTheLayoutCannotType_RefusesBeforePressingAnything()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = Dispatch(sent, []);

    BrokerResponse reply = dispatch.Dispatch("key_sequence", Params("a\uE000b"));

    Assert.Equal("invalid_request", reply.Error?.Code);
    Assert.Empty(sent);
    Assert.Contains("position 1", reply.Error?.Message ?? string.Empty, StringComparison.Ordinal);
    Assert.Contains("nothing was pressed", reply.Error?.Message ?? string.Empty, StringComparison.Ordinal);
  }

  /// <summary>A send failure part-way through is reported as possibly_sent naming how many
  ///     chords landed: the ones before the failure are already in the target.</summary>
  [Fact]
  public void KeySequence_WhenASendFailsPartWay_ReportsPossiblySentNamingHowManyLanded()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = Dispatch(sent, [], chordSucceeds: false);

    BrokerResponse reply = dispatch.Dispatch("key_sequence", Params("abc"));

    Assert.Null(reply.Error);
    string receipt = reply.Result?.GetRawText() ?? string.Empty;
    Assert.Contains("possibly_sent", receipt, StringComparison.Ordinal);
    Assert.Contains("0 of 3", receipt, StringComparison.Ordinal);
  }

  /// <summary>key_sequence reaches a delivery hook, so the foreground gate refuses it on a
  ///     window that is not in front with nothing dispatched.</summary>
  [Fact]
  public void KeySequence_OnANonForegroundWindow_IsRefusedWithNothingDispatched()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = new(new InputDispatchServices(
        () => 9999,
        new InputHooks(SendChord: chord =>
        {
          sent.Add(chord);
          return true;
        }),
        DoubleBacked: true,
        Pause: _ => { }));

    BrokerResponse reply = dispatch.Dispatch("key_sequence", Params("abc"));

    Assert.Equal("foreground_required", reply.Error?.Code);
    Assert.Equal("action_sent=false", reply.Error?.Details);
    Assert.Empty(sent);
  }
}
