using System.Globalization;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Resize, crop, rotate, convert, or inspect one image. The input path and the
///     optional output path are resolved and refused outside the workspace before the seam
///     is touched; a result with no output path is persisted to the session image store.</summary>
public sealed class ImageTransformTool(
    IPathResolver resolver,
    IFileSystemAccess files,
    IFileWriteAccess writer,
    IImageStore images,
    IImageInputCapability vision,
    IImageTransformAccess transform) : ITool, IWorkspaceScopedTool
{
  private readonly IPathResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
  private readonly IFileSystemAccess _files = files ?? throw new ArgumentNullException(nameof(files));
  private readonly IFileWriteAccess _writer = writer ?? throw new ArgumentNullException(nameof(writer));
  private readonly IImageStore _images = images ?? throw new ArgumentNullException(nameof(images));
  private readonly IImageInputCapability _vision = vision ?? throw new ArgumentNullException(nameof(vision));
  private readonly IImageTransformAccess _transform = transform ?? throw new ArgumentNullException(nameof(transform));

  /// <inheritdoc />
  public ITool RootedAt(string workspaceRoot) =>
      new ImageTransformTool(new WorkspacePathResolver(workspaceRoot), _files, _writer, _images, _vision, _transform);

  public ToolDefinition Definition { get; } = new(
      "image_transform",
      "Resize, crop, rotate, convert, or inspect one image (PNG or JPEG). timeoutSeconds, path, and action are " +
      "mandatory; action is one of resize, crop, rotate, convert, metadata. resize needs width and/or height (1..8192; " +
      "one alone preserves aspect ratio); crop needs x, y, width, height; rotate needs angle (90, 180, or 270, " +
      "clockwise); convert needs format (png or jpeg); metadata writes nothing and reports the pixel size. format is " +
      "optional for the other actions (png or jpeg; omit to preserve the input format); quality is the JPEG quality " +
      "1..100 (default 90). When output names a workspace path the result is written there (overwrite defaults to " +
      "false); otherwise it is stored in the session image store. Output begins with an annotation line " +
      "[image_transform destination media-type, WxH, N bytes] (or [image_transform path metadata] WxH media-type), " +
      "and the picture additionally rides the tool result when the model accepts image input. Errors begin with " +
      "Error [Code]:. Error codes: InvalidParameterType, InvalidParameterValue, MissingParameter, UnknownParameter, " +
      "PathOutsideWorkspace, ImageTransformFailed, FileExists, ImageUnwritable.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("path", ToolParameterType.Text,
              "Input image path, workspace-relative or absolute-inside-workspace."),
          new ToolParameter("action", ToolParameterType.Text,
              "Required. One of: resize, crop, rotate, convert, metadata."),
          new ToolParameter("width", ToolParameterType.WholeNumber,
              "Optional. Target width for resize, or crop width, 1..8192.", Minimum: 1),
          new ToolParameter("height", ToolParameterType.WholeNumber,
              "Optional. Target height for resize, or crop height, 1..8192.", Minimum: 1),
          new ToolParameter("x", ToolParameterType.WholeNumber,
              "Optional. Crop origin x, 0..8192.", Minimum: 0),
          new ToolParameter("y", ToolParameterType.WholeNumber,
              "Optional. Crop origin y, 0..8192.", Minimum: 0),
          new ToolParameter("angle", ToolParameterType.WholeNumber,
              "Optional. Clockwise rotation in degrees: 90, 180, or 270.", Minimum: 0),
          new ToolParameter("format", ToolParameterType.Text,
              "Optional. png or jpeg; omit to preserve the input format."),
          new ToolParameter("quality", ToolParameterType.WholeNumber,
              "Optional. JPEG quality 1..100 (default 90).", Minimum: 1),
          new ToolParameter("output", ToolParameterType.Text,
              "Optional. Workspace path to write the result to; omit to store it in the session image store."),
          new ToolParameter("overwrite", ToolParameterType.Flag,
              "Optional. Allow overwriting an existing output file (default false)."),
      ],
      [ToolTimeout.ParameterName, "path", "action"],
      MutatesWorkspace: true,
      Keywords: ["resize image", "crop image", "rotate image", "convert image", "image info"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ImageTransformToolInput> parsed = ImageTransformToolInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<string> resolved = _resolver.Resolve(parsed.Value.Path);
    if (!resolved.IsSuccess)
    {
      return Task.FromResult(Err(resolved.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout,
          token => RunAsync(parsed.Value, resolved.Value, token), ct);
  }

  private async Task<ToolResult> RunAsync(ImageTransformToolInput args, string path, CancellationToken ct)
  {
    Result<byte[]> source = await _files.ReadBytesAsync(path, ct).ConfigureAwait(false);
    return !source.IsSuccess
        ? Err(source.Error)
        : await ApplyAsync(args, path, source.Value, ct).ConfigureAwait(false);
  }

  private async Task<ToolResult> ApplyAsync(
      ImageTransformToolInput args, string path, byte[] source, CancellationToken ct) =>
      args.Action == ImageTransformAction.Metadata
          ? await MetadataAsync(path, source, ct).ConfigureAwait(false)
          : await TransformAsync(args, source, ct).ConfigureAwait(false);

  private async Task<ToolResult> MetadataAsync(string path, byte[] source, CancellationToken ct)
  {
    Result<ImageMetadata> metadata = await _transform.InspectAsync(source, ct).ConfigureAwait(false);
    return !metadata.IsSuccess
        ? Err(metadata.Error)
        : new ToolResult(
            $"[image_transform {path} metadata] " +
            $"{metadata.Value.Width.ToString(CultureInfo.InvariantCulture)}x" +
            $"{metadata.Value.Height.ToString(CultureInfo.InvariantCulture)} {metadata.Value.MediaType}",
            false);
  }

  private async Task<ToolResult> TransformAsync(ImageTransformToolInput args, byte[] source, CancellationToken ct)
  {
    ImageTransformSpec spec = new(
        args.Action, args.Width, args.Height, args.X, args.Y, args.Angle, args.Format, args.Quality);
    Result<TransformedImage> transformed = await _transform.TransformAsync(source, spec, ct).ConfigureAwait(false);
    if (!transformed.IsSuccess)
    {
      return Err(transformed.Error);
    }

    TransformedImage image = transformed.Value;
    Result<string> destination = await DestinationAsync(args, image, ct).ConfigureAwait(false);
    if (!destination.IsSuccess)
    {
      return Err(destination.Error);
    }

    string annotation = $"[image_transform {destination.Value} {image.MediaType}, " +
        $"{image.Width.ToString(CultureInfo.InvariantCulture)}x{image.Height.ToString(CultureInfo.InvariantCulture)}, " +
        $"{image.Bytes.Length.ToString(CultureInfo.InvariantCulture)} bytes]";
    return !_vision.AcceptsImages
        ? new ToolResult(annotation + "\n[image_transform] image withheld: model has no image input", false)
        : new ToolResult(annotation, false,
            Images: [new ToolResultImage(image.MediaType, Convert.ToBase64String(image.Bytes))]);
  }

  private async Task<Result<string>> DestinationAsync(
      ImageTransformToolInput args, TransformedImage image, CancellationToken ct)
  {
    if (args.Output is { } output)
    {
      Result<string> resolved = _resolver.Resolve(output);
      if (!resolved.IsSuccess)
      {
        return resolved;
      }

      Result<FileWriteOutcome> written = await _writer
          .WriteFileBytesAsync(resolved.Value, image.Bytes, args.Overwrite, ct).ConfigureAwait(false);
      return !written.IsSuccess ? Result.Failure<string>(written.Error) : Result.Success(resolved.Value);
    }

    Result<StoredImage> stored = await _images
        .PersistAsync(image.MediaType, image.Bytes, ct).ConfigureAwait(false);
    return !stored.IsSuccess ? Result.Failure<string>(stored.Error) : Result.Success(stored.Value.Path);
  }

  private static ToolResult Err(DomainError error) => new(
      $"Error [{error.Code}]: {error.Message}", true);
}
