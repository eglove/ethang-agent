using CsCheck;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The workspace resolver's containment rule over arbitrary input: a path either
///     resolves inside the workspace root or is refused. The generator mixes relative and
///     rooted forms, '..' segments, and a sibling whose name shares the root's prefix.</summary>
[Trait("Category", "Property")]
public class WorkspacePathResolverPropertyTests
{
  private const string Root = @"C:\work\ws";

  private static readonly string[] RefusalCodes = ["PathOutsideWorkspace", "InvalidPath"];

  private static readonly Gen<string> GenSegment =
      Gen.Int[0, 6].Select(i => new[] { "a", "b", "..", ".", "ws", "ws2", "x y" }[i]);

  private static readonly Gen<string> GenPath =
      from count in Gen.Int[1, 4]
      from segments in GenSegment.Array[count, count]
      from rooted in Gen.Bool
      select rooted ? @"C:\" + string.Join('\\', segments) : string.Join('\\', segments);

  [Fact]
  public void Resolve_ArbitraryPath_IsRefusedOrResolvesInsideTheWorkspace()
  {
    WorkspacePathResolver resolver = new(Root);
    GenPath.Sample(path =>
    {
      Result<string> result = resolver.Resolve(path);
      if (!result.IsSuccess)
      {
        Assert.Contains(result.Error.Code, RefusalCodes);
        return;
      }

      string resolved = result.Value;
      bool inside = string.Equals(resolved, Root, StringComparison.OrdinalIgnoreCase)
          || resolved.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);
      Assert.True(inside, $"'{path}' resolved to '{resolved}', outside '{Root}'");
    });
  }
}
