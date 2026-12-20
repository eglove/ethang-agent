namespace Acme.Tests;

/// <summary>An order's totals, and the tests that hold them.</summary>
public sealed class OrderTests
{
  [Fact]
  public void Total_RoundsHalfUp()
  {
    Order order = new();
    order.Add(new Line("Widget", 1.005m));
    Assert.Equal(1.01m, order.Total);
  }

  [Fact]
  public void Total_IsEmptyForNoLines() => Assert.Equal(0m, new Order().Total);
}
