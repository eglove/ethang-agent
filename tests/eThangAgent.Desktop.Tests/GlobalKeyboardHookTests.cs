namespace eThangAgent.Desktop.Tests;

/// <summary>Raw keyboard hook message handling: only fresh, non-injected, non-system Escape
///     key-downs feed the gesture; key-ups release the held state.</summary>
public class GlobalKeyboardHookTests
{
  private sealed class Clock
  {
    public long Now { get; set; }
  }

  private static DoubleEscapeGesture Gesture(Clock clock, int windowMs = 1000) =>
      new(windowMs, () => clock.Now);

  [Fact]
  public void TwoEscapeKeyDowns_WithKeyUpBetween_Trigger()
  {
    Clock clock = new();
    DoubleEscapeGesture gesture = Gesture(clock);
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, 0));
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyUp, GlobalKeyboardHook.VkEscape, 0));
    clock.Now = 250;
    Assert.True(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, 0));
  }

  [Fact]
  public void KeyDownWithoutKeyUp_IsAutoRepeat_AndDoesNotTrigger()
  {
    Clock clock = new();
    DoubleEscapeGesture gesture = Gesture(clock);
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, 0));
    clock.Now = 100;
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, 0));
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyUp, GlobalKeyboardHook.VkEscape, 0));
    clock.Now = 200;
    Assert.True(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, 0));
  }

  [Theory]
  [InlineData(0x10u)]
  [InlineData(0x02u)]
  public void InjectedEscape_IsIgnored(uint flags)
  {
    Clock clock = new();
    DoubleEscapeGesture gesture = Gesture(clock);
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, flags));
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyUp, GlobalKeyboardHook.VkEscape, flags));
    clock.Now = 100;
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, GlobalKeyboardHook.VkEscape, flags));
  }

  [Fact]
  public void SystemKeyDown_IsIgnored()
  {
    Clock clock = new();
    DoubleEscapeGesture gesture = Gesture(clock);
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmSysKeyDown, GlobalKeyboardHook.VkEscape, 0));
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmSysKeyUp, GlobalKeyboardHook.VkEscape, 0));
    clock.Now = 100;
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmSysKeyDown, GlobalKeyboardHook.VkEscape, 0));
  }

  [Fact]
  public void OtherKeysAndMessages_AreIgnored()
  {
    Clock clock = new();
    DoubleEscapeGesture gesture = Gesture(clock);
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyDown, 0x41, 0));
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, GlobalKeyboardHook.WmKeyUp, 0x41, 0));
    Assert.False(GlobalKeyboardHook.HandleKeyMessage(gesture, 0x0200, GlobalKeyboardHook.VkEscape, 0));
  }
}
