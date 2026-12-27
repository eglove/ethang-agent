namespace StatusLine.Tests;

public sealed class ContextMeterTests
{
    [Fact]
    public void Render_NoWindow_SaysUnknown()
    {
        Assert.Equal("context: unknown", new ContextMeter().Render(10, null));
    }

    [Fact]
    public void Render_HalfTheWindow_SaysFiftyPercent()
    {
        Assert.Equal("context: 50%", new ContextMeter().Render(50, 100));
    }
}
