using System.Text.Json;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The raster gate: two samples of one window are the same picture while no more
///     than a small share of their cells differ beyond tolerance, a grid that changed shape
///     is a resize, and the sampling gate spends a raster sample only once the tree has
///     stopped changing.</summary>
public class RasterSampleTests
{
  private static RasterSample Grid(int columns, int rows, byte value) =>
      new(columns * 10, rows * 10, columns, rows, [.. Enumerable.Repeat(value, columns * rows * 3)]);

  private static RasterSample WithCell(RasterSample sample, int cell, byte value)
  {
    byte[] rgb = [.. sample.Rgb];
    rgb[cell * 3] = value;
    rgb[(cell * 3) + 1] = value;
    rgb[(cell * 3) + 2] = value;
    return sample with { Rgb = rgb };
  }

  [Fact]
  public void Compare_NoBaseline_YieldsNothing() =>
      Assert.Null(RasterDiff.Compare(null, Grid(4, 4, 10)));

  [Fact]
  public void Compare_IdenticalSamples_YieldsNothing()
  {
    RasterSample sample = Grid(4, 4, 10);
    Assert.Null(RasterDiff.Compare(sample, sample with { }));
  }

  [Fact]
  public void Compare_DifferenceWithinTolerance_YieldsNothing()
  {
    RasterSample before = Grid(32, 32, 10);
    RasterSample after = WithCell(before, 0, 30);
    Assert.Null(RasterDiff.Compare(before, after));
  }

  [Fact]
  public void Compare_FewChangedCells_AreBelowTheThreshold()
  {
    RasterSample before = Grid(32, 32, 10);
    RasterSample after = before;
    for (int cell = 0; cell < 5; cell++)
    {
      after = WithCell(after, cell, 200);
    }

    Assert.Null(RasterDiff.Compare(before, after));
  }

  [Fact]
  public void Compare_EnoughChangedCells_YieldTheChange()
  {
    RasterSample before = Grid(32, 32, 10);
    RasterSample after = before;
    for (int cell = 0; cell < 6; cell++)
    {
      after = WithCell(after, cell, 200);
    }

    RasterChange change = Assert.IsType<RasterChange>(RasterDiff.Compare(before, after));
    Assert.Equal(6, change.ChangedSamples);
    Assert.Equal(1024, change.TotalSamples);
    Assert.False(change.Resized);
  }

  [Fact]
  public void Compare_AGridThatChangedShape_IsAResize()
  {
    RasterChange change = Assert.IsType<RasterChange>(RasterDiff.Compare(Grid(4, 4, 10), Grid(8, 4, 10)));
    Assert.True(change.Resized);
  }

  [Fact]
  public void RasterSample_FromTheWire_CarriesTheGridAndItsColours()
  {
    byte[] rgb = [1, 2, 3, 4, 5, 6];
    string json = "{\"width\":20,\"height\":10,\"columns\":2,\"rows\":1,\"data\":\""
        + Convert.ToBase64String(rgb) + "\"}";
    RasterSample sample = Assert.IsType<RasterSample>(RasterSample.From(JsonElement.Parse(json)));

    Assert.Equal(20, sample.Width);
    Assert.Equal(10, sample.Height);
    Assert.Equal(2, sample.Columns);
    Assert.Equal(1, sample.Rows);
    Assert.Equal(rgb, sample.Rgb);
  }

  [Fact]
  public void RasterSample_FromTheWire_WrongLength_FailsClosed()
  {
    string json = "{\"width\":20,\"height\":10,\"columns\":2,\"rows\":1,\"data\":\""
        + Convert.ToBase64String([1, 2, 3]) + "\"}";
    Assert.Null(RasterSample.From(JsonElement.Parse(json)));
  }

  [Fact]
  public void RasterSample_FromTheWire_MissingKey_FailsClosed() =>
      Assert.Null(RasterSample.From(JsonElement.Parse("{\"width\":20,\"height\":10}")));

  private const string Header =
      "\"state_id\":\"s-1\",\"snapshot_mode\":\"full\"," +
      "\"app\":{\"pid\":42,\"name\":\"app\",\"exe\":\"a.exe\",\"aumid\":\"\"}," +
      "\"window\":{\"title\":\"w\",\"window_id\":7,\"bounds\":[0,0,10,10],\"surface_kind\":\"window\",\"surface_lifecycle\":\"stable\"}";

  private static CaptureAppResult Capture(string extra)
  {
    string json = "{" + Header + ",\"elements\":[]" + extra + "}";
    BrokerReply reply = new(1, JsonElement.Parse(json), null);
    return Assert.IsType<CaptureAppResult>(CaptureAppResult.From(reply));
  }

  [Fact]
  public void CaptureAppResult_CarriesTheRasterSample()
  {
    string sample = ",\"raster_sample\":{\"width\":20,\"height\":10,\"columns\":2,\"rows\":1,\"data\":\""
        + Convert.ToBase64String([1, 2, 3, 4, 5, 6]) + "\"}";
    CaptureAppResult capture = Capture(sample);

    RasterSample parsed = Assert.IsType<RasterSample>(capture.RasterSample);
    Assert.Equal(2, parsed.Columns);
  }

  [Fact]
  public void CaptureAppResult_WithoutARasterSample_CarriesNone() =>
      Assert.Null(Capture("").RasterSample);

  [Fact]
  public void SampleParameters_AskForARasterSampleOnlyWhenGated()
  {
    ComputerAppRef app = ComputerAppRef.ByPid(4242, 7);
    JsonElement asked = BrokerComputerAccess.SampleParameters(app, rasterSample: true);
    JsonElement plain = BrokerComputerAccess.SampleParameters(app, rasterSample: false);

    Assert.True(asked.GetProperty("raster_sample").GetBoolean());
    Assert.False(plain.GetProperty("raster_sample").GetBoolean());
    Assert.False(asked.GetProperty("include_screenshot").GetBoolean());
    Assert.True(asked.GetProperty("sample").GetBoolean());
    Assert.True(plain.GetProperty("sample").GetBoolean());
  }

  [Fact]
  public void Gate_ATreeThatKeepsChanging_NeverWantsASample()
  {
    RasterSampleGate gate = new();
    for (int tick = 0; tick < 20; tick++)
    {
      Assert.False(gate.WantsSample());
      gate.Record(treeChanged: true, sampled: false);
    }
  }

  [Fact]
  public void Gate_AnUnchangedTree_WantsASampleOnceAndThenEveryFewTicks()
  {
    RasterSampleGate gate = new(unchangedTicks: 2, everyTicks: 4);
    List<int> sampled = [];
    for (int tick = 1; tick <= 16; tick++)
    {
      bool wants = gate.WantsSample();
      if (wants)
      {
        sampled.Add(tick);
      }

      gate.Record(treeChanged: false, sampled: wants);
    }

    Assert.Equal([5, 9, 13], sampled);
  }

  [Fact]
  public void Gate_ATreeThatChangesAgain_ClosesUntilItSettles()
  {
    RasterSampleGate gate = new(unchangedTicks: 2, everyTicks: 1);
    gate.Record(treeChanged: false, sampled: false);
    gate.Record(treeChanged: false, sampled: false);
    Assert.True(gate.WantsSample());
    gate.Record(treeChanged: true, sampled: false);
    Assert.False(gate.WantsSample());
  }
};
