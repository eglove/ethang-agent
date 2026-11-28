using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using eThangAgent.ToolDomain;
using eThangAgent.Vision.ACL;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>A click on an element carries that element's box to the app, so a refusal can name the
///     coordinate the caller would fall back to. The box is the SAME token the observe row renders,
///     produced by the renderer's own transform over the space that observation stated: a second
///     implementation of the window-to-raster mapping is how the two spaces drift apart, so the
///     assertion is that the token in the wire parameters is a substring of the row the model read.
///     </summary>
public class ClickBoxOnTheWireTests
{
  private const int Pid = 1234;
  private const int WindowId = 77;

  private static string Row(int index, string role, string title, int x, int y, int w, int h) =>
      "{\"index\":" + index + ",\"role\":\"" + role + "\",\"kind\":\"control\","
      + "\"title\":\"" + title + "\",\"value\":null,\"bounds\":[" + x + "," + y + "," + w + "," + h + "],"
      + "\"enabled\":true,\"editable\":false,\"actions\":[],\"focused\":false,\"selected\":false,"
      + "\"pressable\":true,\"has_menu\":false}";

  /// <summary>One capture of a window whose bounds are [100,50,1280,698], carrying a raster so the
  ///     rows are stated in the DELIVERED raster's pixels.</summary>
  private static string CaptureJson(bool withScreenshot, params string[] rows) =>
      "{\"id\":1,\"result\":{\"state_id\":\"s-1\",\"snapshot_mode\":\"full\","
      + "\"app\":{\"pid\":" + Pid + ",\"name\":\"app\"},"
      + "\"window\":{\"title\":\"w\",\"window_id\":" + WindowId + ",\"bounds\":[100,50,1280,698],"
      + "\"surface_kind\":\"window\",\"surface_lifecycle\":\"stable\"},"
      + "\"elements\":[" + string.Join(",", rows) + "]"
      + (withScreenshot
          ? ",\"screenshot\":{\"data\":\"" + SolidPngBase64(1280, 698) + "\",\"width\":1280,\"height\":698,\"blank\":false}"
          : "")
      + "}}";

  private static string SolidPngBase64(int width, int height)
  {
    int stride = width * 4;
    byte[] pixels = new byte[stride * height];
    for (int i = 0; i < pixels.Length; i += 4)
    {
      pixels[i] = 200;
      pixels[i + 1] = 120;
      pixels[i + 2] = 60;
      pixels[i + 3] = 255;
    }

    BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    PngBitmapEncoder encoder = new();
    encoder.Frames.Add(BitmapFrame.Create(source));
    using MemoryStream ms = new();
    encoder.Save(ms);
    return Convert.ToBase64String(ms.ToArray());
  }

  private static ComputerOutcome.Observation Observe(BrokerComputerAccess access, string json)
  {
    BrokerReply reply = BrokerReply.Parse(json) ?? throw new InvalidOperationException("parse failed");
    return Assert.IsType<ComputerOutcome.Observation>(access.CaptureToObservation(reply));
  }

  private static BrokerComputerAccess NewAccess(out BrokerSupervisor supervisor)
  {
    supervisor = new BrokerSupervisor("C:\\no\\such\\host.exe", "ethang-click-box-test", "t");
    return new BrokerComputerAccess(supervisor, new VisionAccess());
  }

  private static ComputerCommand.Click ClickOn(int index) =>
      new(ComputerTarget.Element(index), ComputerAppRef.ByPid(Pid, WindowId));

  /// <summary>The box a click carries is the box the observe row carried for that element, so a
  ///     refusal repeating it names a coordinate the caller has already been shown.
  ///     </summary>
  [Fact]
  public async Task Click_CarriesTheSameBoxTokenTheObserveRowRendered()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        ComputerOutcome.Observation observation = Observe(access,
            CaptureJson(withScreenshot: true, Row(4, "button", "Open", 200, 150, 80, 24)));

        ComputerCommand.Click click = ClickOn(4);
        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
            click, click.Target, out BrokerComputerAccess.ResolvedTarget resolved);
        Assert.Null(failure);

        JsonElement wire = BrokerComputerAccess.ParametersFor(
            click, resolved, BrokerComputerAccess.ResolvedTarget.None);
        string box = wire.GetProperty("box").GetString() ?? "";

        // The element sits at screen (200,150) in a window at (100,50) delivered at its own size,
        // so the row states it 100 pixels right and 100 down: box=[100,100,80,24].
        Assert.Equal("box=[100,100,80,24]", box);
        Assert.Contains(box, observation.TreeText, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>An observation that delivered no raster states its boxes window-relative, and the
  ///     click carries that same token: the space is a property of the observation, not of the
  ///     click, so the two cannot disagree about which pixels a coordinate means.
  ///     </summary>
  [Fact]
  public async Task Click_WithNoDeliveredRaster_CarriesTheWindowRelativeBox()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        ComputerOutcome.Observation observation = Observe(access,
            CaptureJson(withScreenshot: false, Row(2, "text", "Name", 300, 250, 120, 18)));

        ComputerCommand.Click click = ClickOn(2);
        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
            click, click.Target, out BrokerComputerAccess.ResolvedTarget resolved);
        Assert.Null(failure);

        JsonElement wire = BrokerComputerAccess.ParametersFor(
            click, resolved, BrokerComputerAccess.ResolvedTarget.None);
        string box = wire.GetProperty("box").GetString() ?? "";

        Assert.Equal("box=[200,200,120,18]", box);
        Assert.Contains(box, observation.TreeText, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>A selector resolves to an index the caller never named, and the box travels with
  ///     it: the refusal for a control addressed by role and name is as followable as the one for
  ///     an index.</summary>
  [Fact]
  public async Task Click_AddressedBySelector_CarriesTheBoxOfTheResolvedElement()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(withScreenshot: true,
            Row(8, "combobox", "Country", 400, 350, 200, 24)));

        ComputerCommand.Click click = new(ComputerTarget.Selector("combobox", "Country"),
            ComputerAppRef.ByPid(Pid, WindowId));
        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
            click, click.Target, out BrokerComputerAccess.ResolvedTarget resolved);
        Assert.Null(failure);
        Assert.Equal(8, resolved.ElementIndex);

        JsonElement wire = BrokerComputerAccess.ParametersFor(
            click, resolved, BrokerComputerAccess.ResolvedTarget.None);
        Assert.Equal("box=[300,300,200,24]", wire.GetProperty("box").GetString());
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>A click on a window never observed carries no box rather than a fabricated one: the
  ///     space belongs to an observation, and inventing one would name pixels of an image the
  ///     caller never received.</summary>
  [Fact]
  public async Task Click_OnAWindowNeverObserved_CarriesNoBox()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        ComputerCommand.Click click = ClickOn(4);
        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(click, click.Target, out _);

        Assert.NotNull(failure);
        Assert.Equal(ComputerErrorCodes.ElementUnavailable, failure.Code);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>A coordinate click carries no box: there is no element, so there is nothing to
  ///     state one about.</summary>
  [Fact]
  public async Task CoordinateClick_CarriesNoBox()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(withScreenshot: true, Row(1, "button", "Open", 200, 150, 80, 24)));

        ComputerCommand.Click click = new(ComputerTarget.Coordinate(10, 20),
            ComputerAppRef.ByPid(Pid, WindowId));
        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
            click, click.Target, out BrokerComputerAccess.ResolvedTarget resolved);
        Assert.Null(failure);

        JsonElement wire = BrokerComputerAccess.ParametersFor(
            click, resolved, BrokerComputerAccess.ResolvedTarget.None);
        Assert.False(wire.TryGetProperty("box", out _));
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }
}
