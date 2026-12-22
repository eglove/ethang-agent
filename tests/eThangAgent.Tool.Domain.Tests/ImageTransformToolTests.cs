using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

public class ImageTransformToolTests
{
  private const string Root = @"C:\ws";

  private static (ImageTransformTool Tool, Fakes F) Make(
      Result<ImageMetadata>? inspect = null, Result<TransformedImage>? transform = null, bool vision = true)
  {
    Fakes f = new();
    f.Transform.InspectOutcome = inspect ?? Result.Success(new ImageMetadata(100, 50, "image/png"));
    f.Transform.TransformOutcome = transform ?? Result.Success(new TransformedImage([1, 2, 3], 50, 25, "image/png"));
    f.VisionAccess.AcceptsImages = vision;
    return (new ImageTransformTool(
        new WorkspacePathResolver(Root), f.Files, f.Writer, f.Images, f.VisionAccess, f.Transform), f);
  }

  private static Task<ToolResult> Call(ImageTransformTool tool, string args) =>
      tool.ExecuteAsync(new RawToolInput("image_transform", args), ct: TestContext.Current.CancellationToken);

  [Fact]
  public async Task MissingPath_ReturnsError()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"metadata\"}");
    Assert.True(result.IsError);
    Assert.Contains("path", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MissingAction_ReturnsError()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\"}");
    Assert.True(result.IsError);
    Assert.Contains("action", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownAction_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\",\"action\":\"sharpen\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
    Assert.Contains("sharpen", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ResizeWithoutDimensions_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\",\"action\":\"resize\"}");
    Assert.True(result.IsError);
    Assert.Contains("width", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task CropMissingRect_Rejected()
  {
    ToolResult result = await Call(Make().Tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\",\"action\":\"crop\",\"x\":0,\"y\":0}");
    Assert.True(result.IsError);
    Assert.Contains("width", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RotateInvalidAngle_Rejected()
  {
    ToolResult result = await Call(Make().Tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\",\"action\":\"rotate\",\"angle\":45}");
    Assert.True(result.IsError);
    Assert.Contains("angle", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ConvertWithoutFormat_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\",\"action\":\"convert\"}");
    Assert.True(result.IsError);
    Assert.Contains("format", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_Rejected()
  {
    ToolResult result = await Call(Make().Tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.png\",\"action\":\"metadata\",\"blur\":2}");
    Assert.True(result.IsError);
    Assert.Contains("Unknown parameter", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task PathOutsideWorkspace_Rejected()
  {
    (ImageTransformTool tool, Fakes f) = Make();
    ToolResult result = await Call(tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"C:\\\\elsewhere\\\\a.png\",\"action\":\"metadata\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [PathOutsideWorkspace]", result.Content, StringComparison.Ordinal);
    Assert.False(f.Files.ReadCalled);
  }

  [Fact]
  public async Task Metadata_RendersDimensions()
  {
    ToolResult result = await Call(Make().Tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"assets/a.png\",\"action\":\"metadata\"}");
    Assert.False(result.IsError);
    Assert.Equal("[image_transform C:\\ws\\assets\\a.png metadata] 100x50 image/png", result.Content);
  }

  [Fact]
  public async Task Resize_WithOutput_WritesBytesAndRendersAnnotation()
  {
    (ImageTransformTool tool, Fakes f) = Make();
    ToolResult result = await Call(tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"assets/a.png\",\"action\":\"resize\",\"width\":50,\"height\":25,\"output\":\"assets/small.png\"}");
    Assert.False(result.IsError);
    Assert.Equal("[image_transform C:\\ws\\assets\\small.png image/png, 50x25, 3 bytes]", result.Content);
    Assert.Equal("C:\\ws\\assets\\small.png", f.Writer.LastPath);
    Assert.Equal(3, f.Writer.LastBytes!.Length);
  }

  [Fact]
  public async Task Resize_WithoutOutput_PersistsToImageStore()
  {
    (ImageTransformTool tool, Fakes f) = Make();
    ToolResult result = await Call(tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"assets/a.png\",\"action\":\"resize\",\"width\":50}");
    Assert.False(result.IsError);
    Assert.Equal("[image_transform C:\\tmp\\stored.png image/png, 50x25, 3 bytes]", result.Content);
    Assert.Equal("C:\\tmp\\stored.png", f.Images.LastPath);
    Assert.False(f.Writer.Called);
  }

  [Fact]
  public async Task TransformError_Surfaces()
  {
    (ImageTransformTool tool, _) = Make(transform: Result.Failure<TransformedImage>(
        new DomainError("ImageTransformFailed", "could not decode")));
    ToolResult result = await Call(tool,
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"assets/a.png\",\"action\":\"resize\",\"width\":50}");
    Assert.True(result.IsError);
    Assert.Contains("Error [ImageTransformFailed]: could not decode", result.Content, StringComparison.Ordinal);
  }

  private sealed class Fakes
  {
    public FakeImageTransformAccess Transform { get; } = new();
    public FakeFiles Files { get; } = new();
    public FakeWriter Writer { get; } = new();
    public FakeImageStore Images { get; } = new();
    public FakeVision VisionAccess { get; } = new();
  }

  private sealed class FakeImageTransformAccess : IImageTransformAccess
  {
    public Result<ImageMetadata> InspectOutcome { get; set; } = Result.Success(new ImageMetadata(1, 1, "image/png"));
    public Result<TransformedImage> TransformOutcome { get; set; } = Result.Success(new TransformedImage([1], 1, 1, "image/png"));
    public ImageTransformSpec? LastSpec { get; private set; }

    public Task<Result<ImageMetadata>> InspectAsync(byte[] source, CancellationToken ct = default) =>
        Task.FromResult(InspectOutcome);

    public Task<Result<TransformedImage>> TransformAsync(byte[] source, ImageTransformSpec spec, CancellationToken ct = default)
    {
      LastSpec = spec;
      return Task.FromResult(TransformOutcome);
    }
  }

  private sealed class FakeFiles : IFileSystemAccess
  {
    public bool ReadCalled { get; private set; }

    public Task<Result<FileRead>> ReadLinesAsync(string path, int startLine, int endLine, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default)
    {
      ReadCalled = true;
      return Task.FromResult(Result.Success<byte[]>([9, 9]));
    }
  }

  private sealed class FakeWriter : IFileWriteAccess
  {
    public bool Called { get; private set; }
    public string? LastPath { get; private set; }
    public byte[]? LastBytes { get; private set; }

    public Task<Result<FileWriteOutcome>> WriteFileAsync(string path, string content, bool overwrite, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<FileWriteOutcome>> WriteFileLinesAsync(string path, IReadOnlyList<string> lines, bool overwrite, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<FileWriteOutcome>> WriteFileBytesAsync(string path, byte[] bytes, bool overwrite, CancellationToken ct = default)
    {
      Called = true;
      LastPath = path;
      LastBytes = bytes;
      return Task.FromResult(Result.Success(new FileWriteOutcome(true, bytes.Length, LineEnding.Lf)));
    }
  }

  private sealed class FakeImageStore : IImageStore
  {
    public string? LastPath { get; private set; }

    public Task<Result<StoredImage>> PersistAsync(string mediaType, byte[] bytes, CancellationToken ct = default)
    {
      LastPath = "C:\\tmp\\stored.png";
      return Task.FromResult(Result.Success(new StoredImage(LastPath, "stored.png", mediaType)));
    }

    public Task<Result<StoredImage>> PersistBase64Async(string mediaType, string base64Data, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<StoredImageContent>> ResolveAsync(string path, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<int>> SweepAsync(IReadOnlySet<string> referencedPaths, CancellationToken ct = default) =>
        throw new NotSupportedException();
  }

  private sealed class FakeVision : IImageInputCapability
  {
    public bool AcceptsImages { get; set; } = true;
  }
}
