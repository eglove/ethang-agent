using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using SkiaSharp;

namespace eThangAgent.ImageComposition.ACL.Tests;

public class SkiaImageTransformAccessTests
{
  private static byte[] Png(int width, int height)
  {
    using SKBitmap bitmap = new(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
    using SKCanvas canvas = new(bitmap);
    canvas.Clear(SKColors.Red);
    using SKImage image = SKImage.FromBitmap(bitmap);
    using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
  }

  private static ImageTransformSpec Spec(
      ImageTransformAction action, int? width = null, int? height = null,
      int? x = null, int? y = null, int? angle = null, string? format = null) =>
      new(action, width, height, x, y, angle, format, null);

  [Fact]
  public async Task Inspect_ReportsDimensionsAndMediaType()
  {
    Result<ImageMetadata> result = await new SkiaImageTransformAccess()
        .InspectAsync(Png(40, 20), TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal(40, result.Value.Width);
    Assert.Equal(20, result.Value.Height);
    Assert.Equal("image/png", result.Value.MediaType);
  }

  [Fact]
  public async Task Resize_ReturnsRequestedSize()
  {
    Result<TransformedImage> result = await new SkiaImageTransformAccess()
        .TransformAsync(Png(40, 20), Spec(ImageTransformAction.Resize, width: 10, height: 5),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal(10, result.Value.Width);
    Assert.Equal(5, result.Value.Height);
    Assert.Equal("image/png", result.Value.MediaType);
  }

  [Fact]
  public async Task Resize_OneDimensionPreservesAspectRatio()
  {
    Result<TransformedImage> result = await new SkiaImageTransformAccess()
        .TransformAsync(Png(40, 20), Spec(ImageTransformAction.Resize, width: 20),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal(20, result.Value.Width);
    Assert.Equal(10, result.Value.Height);
  }

  [Fact]
  public async Task Crop_ReturnsRequestedSize()
  {
    Result<TransformedImage> result = await new SkiaImageTransformAccess()
        .TransformAsync(Png(40, 20), Spec(ImageTransformAction.Crop, x: 5, y: 5, width: 10, height: 8),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal(10, result.Value.Width);
    Assert.Equal(8, result.Value.Height);
  }

  [Fact]
  public async Task Crop_OutOfBounds_IsTypedError()
  {
    Result<TransformedImage> result = await new SkiaImageTransformAccess()
        .TransformAsync(Png(40, 20), Spec(ImageTransformAction.Crop, x: 35, y: 0, width: 10, height: 8),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(result.IsSuccess);
    Assert.Equal("ImageTransformFailed", result.Error?.Code);
  }

  [Fact]
  public async Task Rotate90_SwapsDimensions()
  {
    Result<TransformedImage> result = await new SkiaImageTransformAccess()
        .TransformAsync(Png(40, 20), Spec(ImageTransformAction.Rotate, angle: 90),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal(20, result.Value.Width);
    Assert.Equal(40, result.Value.Height);
  }

  [Fact]
  public async Task Convert_ToJpeg_ReturnsJpegBytes()
  {
    Result<TransformedImage> result = await new SkiaImageTransformAccess()
        .TransformAsync(Png(40, 20), Spec(ImageTransformAction.Convert, format: "jpeg"),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal("image/jpeg", result.Value.MediaType);
    Assert.True(ImageFormats.JpegBytes(result.Value.Bytes));
  }
}
