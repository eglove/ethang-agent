using eThangAgent.SharedKernel;
using FsCheck;
using FsCheck.Fluent;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The workspace resolver's containment rule over arbitrary input, checked with
///     FsCheck's generator and shrinker: a path either resolves inside the workspace root
///     or is refused.</summary>
public class WorkspacePathResolverFsCheckPropertyTests
{
  private const string Root = @"C:\work\ws";

  private static readonly Gen<string> GenSegment =
      Gen.Elements("a", "b", "..", ".", "ws", "ws2", "x y");

  private static readonly Gen<string> GenPath =
      Gen.Choose(1, 4)
          .SelectMany(count => Gen.ArrayOf(GenSegment, count))
          .SelectMany(segments => Gen.Elements(false, true)
              .Select(rooted => rooted ? @"C:\" + string.Join('\\', segments) : string.Join('\\', segments)));

  [Fact]
  public void Resolve_ArbitraryPath_IsRefusedOrResolvesInsideTheWorkspace()
  {
    WorkspacePathResolver resolver = new(Root);
    Prop.ForAll(Arb.From(GenPath), path =>
    {
      Result<string> result = resolver.Resolve(path);
      if (!result.IsSuccess)
      {
        return result.Error.Code is "PathOutsideWorkspace" or "InvalidPath";
      }

      string resolved = result.Value;
      return string.Equals(resolved, Root, StringComparison.OrdinalIgnoreCase)
          || resolved.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);
    }).QuickCheckThrowOnFailure();
  }
}
