using eThangAgent.SharedKernel;
using FsCheck;
using FsCheck.Fluent;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The workspace resolver's containment rule fuzzed with FsCheck's generators and
///     shrinkers: an arbitrary string either resolves inside the workspace root, is refused
///     with a domain error, or fails the property.</summary>
[Trait("Category", "Property")]
public class WorkspacePathResolverFsCheckPropertyTests
{
  private const string Root = @"C:\work\ws";

  private static readonly Gen<string> GenSegment = Gen.Elements(
      "a", "b", "..", ".", "ws", "ws2", "x y", "CON", "nul", "a.", "a ", ".. ", "...", "é", "中");

  private static readonly Gen<string> GenStructuredPath =
      Gen.Choose(1, 5)
          .SelectMany(count => Gen.ArrayOf(GenSegment, count))
          .SelectMany(segments => Gen.Elements(
              string.Join('\\', segments),
              @"C:\" + string.Join('\\', segments),
              @"D:\" + string.Join('\\', segments),
              @"\\server\share\" + string.Join('\\', segments),
              string.Join('/', segments),
              "C:" + string.Join('\\', segments)));

  private static readonly Gen<string> GenPath =
      ArbMap.Default.GeneratorFor<string>().Or(GenStructuredPath);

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
