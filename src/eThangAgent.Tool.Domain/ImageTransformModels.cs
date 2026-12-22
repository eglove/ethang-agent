using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>The operations image_transform performs on one image.</summary>
public enum ImageTransformAction
{
  Resize,
  Crop,
  Rotate,
  Convert,
  Metadata,
}

/// <summary>One validated transform request. Nullable members are absent when the action does
///     not use them; <paramref name="Format"/> is "png" or "jpeg" (null preserves the input
///     format); <paramref name="Quality"/> is the JPEG quality 1..100.</summary>
public sealed record ImageTransformSpec(
    ImageTransformAction Action,
    int? Width,
    int? Height,
    int? X,
    int? Y,
    int? Angle,
    string? Format,
    int? Quality);

/// <summary>An image's pixel size and sniffed media type.</summary>
public sealed record ImageMetadata(int Width, int Height, string MediaType);

/// <summary>A transformed image: the encoded bytes, the pixel size they encode, and the
///     media type (image/png or image/jpeg).</summary>
/// <param name="Bytes">The encoded image bytes, non-empty.</param>
/// <param name="Width">The output width in pixels.</param>
/// <param name="Height">The output height in pixels.</param>
/// <param name="MediaType">The output media type.</param>
// CA1819: the positional byte[] member IS the payload; a copy-per-read would duplicate a
// multi-megabyte image.
#pragma warning disable CA1819
public sealed record TransformedImage(byte[] Bytes, int Width, int Height, string MediaType);
#pragma warning restore CA1819

/// <summary>Inspects and transforms images. The implementation owns the rasterizer; the
///     domain owns the vocabulary and the validation, so a second renderer could replace the
///     first without a caller noticing. Every failure is a typed result, never an exception.</summary>
public interface IImageTransformAccess
{
  /// <summary>Reads the image's pixel size and media type.</summary>
  Task<Result<ImageMetadata>> InspectAsync(byte[] source, CancellationToken ct = default);

  /// <summary>Applies <paramref name="spec"/> to <paramref name="source"/> and returns the
  ///     encoded result.</summary>
  Task<Result<TransformedImage>> TransformAsync(byte[] source, ImageTransformSpec spec, CancellationToken ct = default);
}
