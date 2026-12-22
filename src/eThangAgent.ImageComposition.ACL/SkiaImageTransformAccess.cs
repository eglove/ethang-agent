using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using SkiaSharp;

namespace eThangAgent.ImageComposition.ACL;

/// <summary><see cref="IImageTransformAccess"/> over SkiaSharp: decode, apply one operation
///     (resize, crop, rotate, convert), and re-encode as PNG or JPEG. Every failure is a
///     typed result, never an exception.</summary>
public sealed class SkiaImageTransformAccess : IImageTransformAccess
{
  /// <inheritdoc />
  public Task<Result<ImageMetadata>> InspectAsync(byte[] source, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(source);
    ct.ThrowIfCancellationRequested();
    return Task.FromResult(Inspect(source));
  }

  /// <inheritdoc />
  public Task<Result<TransformedImage>> TransformAsync(
      byte[] source, ImageTransformSpec spec, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(spec);
    ct.ThrowIfCancellationRequested();
    return Task.FromResult(Transform(source, spec));
  }

  private static Result<ImageMetadata> Inspect(byte[] source)
  {
    using SKBitmap? bitmap = SKBitmap.Decode(source);
    return bitmap is null
      ? Result.Failure<ImageMetadata>(new DomainError("ImageTransformFailed",
          "The bytes could not be decoded as an image."))
      : Result.Success(new ImageMetadata(
          bitmap.Width, bitmap.Height, ImageFormats.SniffMediaType(source) ?? "application/octet-stream"));
  }

  private static Result<TransformedImage> Transform(byte[] source, ImageTransformSpec spec)
  {
    using SKBitmap? decoded = SKBitmap.Decode(source);
    if (decoded is null)
    {
      return Result.Failure<TransformedImage>(new DomainError("ImageTransformFailed",
          "The bytes could not be decoded as an image."));
    }

    if (spec.Action == ImageTransformAction.Crop && !WithinBounds(decoded, spec))
    {
      return Result.Failure<TransformedImage>(new DomainError("ImageTransformFailed",
          $"The crop rectangle exceeds the image bounds ({decoded.Width}x{decoded.Height})."));
    }

    using SKBitmap result = Apply(decoded, spec);
    return Encode(result, spec, source);
  }

  private static Result<TransformedImage> Encode(SKBitmap result, ImageTransformSpec spec, byte[] source)
  {
    string format = spec.Format ?? DefaultFormat(source);
    SKEncodedImageFormat encoded = format == "jpeg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
    string mediaType = format == "jpeg" ? ImagePayload.Jpeg : ImagePayload.Png;
    using SKImage image = SKImage.FromBitmap(result);
    using SKData? data = image.Encode(encoded, spec.Quality ?? 90);
    return data is null
      ? Result.Failure<TransformedImage>(new DomainError("ImageTransformFailed", "The result could not be encoded."))
      : Result.Success(new TransformedImage(data.ToArray(), result.Width, result.Height, mediaType));
  }

  private static string DefaultFormat(byte[] source) => ImageFormats.JpegBytes(source) ? "jpeg" : "png";

  private static SKBitmap Apply(SKBitmap source, ImageTransformSpec spec) => spec.Action switch
  {
    ImageTransformAction.Resize => Resize(source, spec),
    ImageTransformAction.Crop => Crop(source, spec),
    ImageTransformAction.Rotate => Rotate(source, spec),
    ImageTransformAction.Convert => source.Copy(),
    ImageTransformAction.Metadata => source.Copy(),
    _ => source.Copy(),
  };

  private static bool WithinBounds(SKBitmap source, ImageTransformSpec spec) =>
      spec.X!.Value + spec.Width!.Value <= source.Width
      && spec.Y!.Value + spec.Height!.Value <= source.Height;

  private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

  private static SKBitmap Resize(SKBitmap source, ImageTransformSpec spec)
  {
    int width = spec.Width ?? Scaled(source.Width, spec.Height!.Value, source.Height);
    int height = spec.Height ?? Scaled(source.Height, spec.Width!.Value, source.Width);
    SKBitmap target = new(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
    using SKCanvas canvas = new(target);
    using SKPaint paint = new();
    canvas.DrawBitmap(source, new SKRect(0, 0, width, height), Sampling, paint);
    return target;
  }

  private static int Scaled(int from, int to, int other) =>
      Math.Max(1, (int)Math.Round((double)from * to / other, MidpointRounding.AwayFromZero));

  private static SKBitmap Crop(SKBitmap source, ImageTransformSpec spec)
  {
    int x = spec.X!.Value;
    int y = spec.Y!.Value;
    int width = spec.Width!.Value;
    int height = spec.Height!.Value;
    SKBitmap target = new(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
    using SKCanvas canvas = new(target);
    using SKPaint paint = new();
    canvas.DrawBitmap(source, new SKRect(x, y, x + width, y + height), new SKRect(0, 0, width, height), Sampling, paint);
    return target;
  }

  private static SKBitmap Rotate(SKBitmap source, ImageTransformSpec spec)
  {
    int angle = spec.Angle!.Value;
    bool swap = angle is 90 or 270;
    int width = swap ? source.Height : source.Width;
    int height = swap ? source.Width : source.Height;
    SKBitmap target = new(new SKImageInfo(width, height, source.ColorType, source.AlphaType));
    using SKCanvas canvas = new(target);
    using SKPaint paint = new();
    canvas.Translate(width / 2f, height / 2f);
    canvas.RotateDegrees(angle);
    canvas.Translate(-source.Width / 2f, -source.Height / 2f);
    canvas.DrawBitmap(source, 0, 0, Sampling, paint);
    return target;
  }
}
