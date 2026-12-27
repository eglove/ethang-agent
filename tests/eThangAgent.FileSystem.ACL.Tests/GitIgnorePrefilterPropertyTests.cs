using System.Text.RegularExpressions;
using CsCheck;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>The gitignore prefilter skips the library for a file whose path contains none of the
///     literals the rules require. That shortcut is only sound if it never answers "not ignored"
///     for a path the library would ignore, so this compares the search's answer with the
///     library's own over generated rules and file names.</summary>
[Trait("Category", "Property")]
public sealed partial class GitIgnorePrefilterPropertyTests : IDisposable
{
  private readonly string _root = Path.Combine(TestTempRoot.Root, "ethang-gitignore-prop-" + Guid.NewGuid().ToString("N"));

  public GitIgnorePrefilterPropertyTests() => _ = Directory.CreateDirectory(_root);

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private static CancellationToken Ct => TestContext.Current.CancellationToken;

  [GeneratedRegex("needle")]
  private static partial Regex Needle();

  private static readonly Gen<string> GenLetters = Gen.String[Gen.Char['a', 'c'], 1, 4];

  private static readonly Gen<string> GenRule = Gen.OneOf(
      GenLetters,
      GenLetters.Select(s => "*." + s),
      GenLetters.Select(s => s + "/"),
      GenLetters.Select(s => "!" + s),
      GenLetters.Select(s => s + "*"),
      GenLetters.Select(s => "*" + s),
      GenLetters.Select(s => s + " "),
      GenLetters.Select(s => "[ab]" + s),
      GenLetters.Select(s => "**/" + s),
      GenLetters.Select(s => "\\." + s),
      Gen.Const("**"),
      Gen.Const("*"),
      Gen.Const("?"));

  private static readonly Gen<string> GenFileName =
      from stem in GenLetters
      from extension in Gen.OneOf(Gen.Const(""), GenLetters.Select(s => "." + s))
      select stem + extension;

  [Fact]
  public void Search_RespectGitignore_AgreesWithTheLibrary()
  {
    (from rules in GenRule.Array[1, 4]
     from names in GenFileName.Array[1, 5]
     select (Rules: rules, Names: names)).Sample(sample =>
    {
      string directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
      _ = Directory.CreateDirectory(directory);
      File.WriteAllText(Path.Combine(directory, ".gitignore"), string.Join("\n", sample.Rules) + "\n");
      string[] files = [.. sample.Names.Distinct(StringComparer.Ordinal)];
      foreach (string name in files)
      {
        File.WriteAllText(Path.Combine(directory, name), "needle\n");
      }

      Ignore.Ignore library = new();
      _ = library.Add(sample.Rules);
      List<string> expected = [.. files.Where(name => !library.IsIgnored(name)).Order(StringComparer.Ordinal)];

      DirectContentSearchAccess search = new();
      Result<ContentSearchResult> result = search
          .SearchRegexAsync(directory, new ContentRegexQuery(Needle(), respectGitignore: true),
              new ContentSearchLimits(1000, 1024 * 1024, 400), Ct)
          .GetAwaiter().GetResult();
      Assert.True(result.IsSuccess, result.IsSuccess ? "search failed" : result.Error.Message);
      List<string> actual = [.. result.Value.Matches
          .Select(match => Path.GetFileName(match.Path))
          .Where(name => name != ".gitignore")
          .Distinct(StringComparer.Ordinal)
          .Order(StringComparer.Ordinal)];

      Assert.Equal(expected, actual);
      Directory.Delete(directory, true);
    }, iter: 200);
  }
}
