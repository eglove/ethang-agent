using System.IO.Compression;
using System.Security.Cryptography;
using eThangAgent.TestSupport;

namespace eThangAgent.Release.Tests;

/// <summary>The pack command: a published directory becomes the release archive, its checksum
///     and the winget manifests that describe it.</summary>
public sealed class PackTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-release").FullName;

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, recursive: true);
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

  [Fact]
  public void Pack_APublishedDirectory_WritesTheArchiveItsChecksumAndTheManifests()
  {
    string publish = Publish();
    string dist = Path.Combine(_root, "dist");

    (int exit, string printed, string refused) = Run(
        "pack", "--publish", publish, "--out", dist, "--version", "1.2.3");

    Assert.Equal(0, exit);
    Assert.Equal(string.Empty, refused);
    string archive = Path.Combine(dist, "eThangAgent-1.2.3-win-x64.zip");
    Assert.True(File.Exists(archive), printed);
    Assert.Contains("archive=" + archive, printed, StringComparison.Ordinal);
    Assert.Contains("debug-symbols-removed=1", printed, StringComparison.Ordinal);
    Assert.False(File.Exists(Path.Combine(publish, "ethang-agent.pdb")), "the debug symbols stayed in the publish directory");

    using (ZipArchive zip = ZipFile.OpenRead(archive))
    {
      string[] entries = [.. zip.Entries.Select(entry => entry.FullName)];
      Assert.Contains("ethang-agent.exe", entries);
      Assert.Contains("eThangAgent.Api.exe", entries);
      Assert.DoesNotContain(entries, entry => entry.EndsWith(".pdb", StringComparison.Ordinal));
    }

    string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
    Assert.Contains("sha256=" + sha256, printed, StringComparison.Ordinal);
    Assert.Equal(sha256 + "  eThangAgent-1.2.3-win-x64.zip\n", File.ReadAllText(archive + ".sha256"));

    string winget = Path.Combine(dist, "winget");
    Assert.Contains("PackageVersion: 1.2.3", File.ReadAllText(Path.Combine(winget, "eThang.agent.yaml")), StringComparison.Ordinal);
    Assert.Contains("PackageVersion: 1.2.3", File.ReadAllText(Path.Combine(winget, "eThang.agent.locale.en-US.yaml")), StringComparison.Ordinal);
    string installer = File.ReadAllText(Path.Combine(winget, "eThang.agent.installer.yaml"));
    Assert.Contains("PackageVersion: 1.2.3", installer, StringComparison.Ordinal);
    Assert.Contains("InstallerSha256: " + sha256, installer, StringComparison.Ordinal);
    Assert.Contains("releases/download/v1.2.3/eThangAgent-1.2.3-win-x64.zip", installer, StringComparison.Ordinal);
  }

  [Fact]
  public void Pack_TwiceIntoTheSameDirectory_ReplacesTheArchive()
  {
    string publish = Publish();
    string dist = Path.Combine(_root, "dist");

    Assert.Equal(0, Run("pack", "--publish", publish, "--out", dist, "--version", "1.2.3").Exit);
    (int exit, _, string refused) = Run("pack", "--publish", publish, "--out", dist, "--version", "1.2.3");

    Assert.Equal(0, exit);
    Assert.Equal(string.Empty, refused);
  }

  [Fact]
  public void Pack_APublishDirectoryThatIsNotThere_Refuses()
  {
    (int exit, _, string refused) = Run(
        "pack", "--publish", Path.Combine(_root, "missing"), "--out", Path.Combine(_root, "dist"), "--version", "1.2.3");

    Assert.Equal(1, exit);
    Assert.Contains("publish directory not found", refused, StringComparison.Ordinal);
  }

  [Fact]
  public void Pack_APublishDirectoryWithoutTheLauncher_Refuses()
  {
    string publish = Path.Combine(_root, "publish");
    _ = Directory.CreateDirectory(publish);

    (int exit, _, string refused) = Run(
        "pack", "--publish", publish, "--out", Path.Combine(_root, "dist"), "--version", "1.2.3");

    Assert.Equal(1, exit);
    Assert.Contains("executable not found in the publish directory", refused, StringComparison.Ordinal);
  }

  [Fact]
  public void Pack_AMissingOption_PrintsTheUsage()
  {
    (int exit, _, string refused) = Run("pack", "--publish", _root, "--out", _root);

    Assert.Equal(2, exit);
    Assert.Contains("usage: eThangAgent.Release pack", refused, StringComparison.Ordinal);
  }

  [Fact]
  public void Pack_AnUnknownOption_PrintsTheUsage()
  {
    (int exit, _, string refused) = Run("pack", "--publish", _root, "--out", _root, "--version", "1.2.3", "--repo-root", _root);

    Assert.Equal(2, exit);
    Assert.Contains("usage: eThangAgent.Release pack", refused, StringComparison.Ordinal);
  }

  [Fact]
  public void Run_AnUnknownCommand_PrintsTheUsage()
  {
    (int exit, _, string refused) = Run("ship-it");

    Assert.Equal(2, exit);
    Assert.Contains("usage: eThangAgent.Release pack", refused, StringComparison.Ordinal);
  }

  private static (int Exit, string Output, string Error) Run(params string[] args)
  {
    using StringWriter output = new();
    using StringWriter error = new();
    int exit = Program.Run(args, output, error);
    return (exit, output.ToString(), error.ToString());
  }

  private string Publish()
  {
    string publish = Path.Combine(_root, "publish");
    _ = Directory.CreateDirectory(publish);
    File.WriteAllText(Path.Combine(publish, "ethang-agent.exe"), "launcher");
    File.WriteAllText(Path.Combine(publish, "eThangAgent.Api.exe"), "api");
    File.WriteAllText(Path.Combine(publish, "ethang-agent.pdb"), "symbols");
    return publish;
  }
}
