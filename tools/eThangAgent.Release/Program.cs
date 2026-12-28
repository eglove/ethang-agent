using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace eThangAgent.Release;

/// <summary>Turns a published build into the release archive and the winget manifests that describe it.</summary>
internal static class Program
{
  private const string PackageIdentifier = "eThang.agent";
  private const string ManifestSchemaVersion = "1.12.0";
  private const string Repository = "eThang-Org/ethang-agent";
  private const string RuntimeIdentifier = "win-x64";
  private const string LauncherFileName = "ethang-agent.exe";
  private const string ApiFileName = "eThangAgent.Api.exe";
  private const string Usage =
      "usage: eThangAgent.Release pack --publish <dir> --out <dir> --version <version> [--repo-root <dir>]";

  private static int Main(string[] args)
  {
    if (args.Length == 0 || !string.Equals(args[0], "pack", StringComparison.Ordinal))
    {
      Console.Error.WriteLine(Usage);
      return 2;
    }

    if (!TryParseOptions(args, out Options options))
    {
      Console.Error.WriteLine(Usage);
      return 2;
    }

    string publishDir = Path.GetFullPath(options.Publish);
    if (!Directory.Exists(publishDir))
    {
      string missing = $"publish directory not found: {publishDir}";
      Console.Error.WriteLine(missing);
      return 1;
    }

    foreach (string required in new[] { LauncherFileName, ApiFileName })
    {
      string executable = Path.Combine(publishDir, required);
      if (!File.Exists(executable))
      {
        Console.Error.WriteLine($"executable not found in the publish directory: {executable}");
        return 1;
      }
    }

    if (!TryReadDeclaredVersion(options.RepoRoot, out string declared))
    {
      return 1;
    }

    if (!string.Equals(declared, options.Version, StringComparison.Ordinal))
    {
      string mismatch = $"version '{options.Version}' does not match <Version>{declared}</Version> in Directory.Build.props";
      Console.Error.WriteLine(mismatch);
      return 1;
    }

    string outDir = Path.GetFullPath(options.Out);
    _ = Directory.CreateDirectory(outDir);

    int symbolsRemoved = RemoveDebugSymbols(publishDir);
    string archive = CreateArchive(publishDir, outDir, options.Version);
    string sha256 = ComputeSha256(archive);
    string checksum = WriteChecksum(archive, sha256);

    string manifestDir = Path.Combine(outDir, "winget");
    _ = Directory.CreateDirectory(manifestDir);
    WriteManifests(manifestDir, options.Version, sha256, Path.GetFileName(archive));

    StringBuilder summary = new();
    Line(summary, "archive=" + archive);
    Line(summary, "sha256=" + sha256);
    Line(summary, "checksum=" + checksum);
    Line(summary, "manifests=" + manifestDir);
    Line(summary, "debug-symbols-removed=" + symbolsRemoved.ToString(CultureInfo.InvariantCulture));
    Console.WriteLine(summary.ToString());
    return 0;
  }

  private static bool TryParseOptions(string[] args, out Options options)
  {
    options = new Options(string.Empty, string.Empty, string.Empty, ".");
    string publish = string.Empty;
    string output = string.Empty;
    string version = string.Empty;
    string repoRoot = ".";

    for (int index = 1; index < args.Length; index += 2)
    {
      if (index + 1 >= args.Length)
      {
        return false;
      }

      switch (args[index])
      {
        case "--publish":
          publish = args[index + 1];
          break;
        case "--out":
          output = args[index + 1];
          break;
        case "--version":
          version = args[index + 1];
          break;
        case "--repo-root":
          repoRoot = args[index + 1];
          break;
        default:
          return false;
      }
    }

    if (publish.Length == 0 || output.Length == 0 || version.Length == 0)
    {
      return false;
    }

    options = new Options(publish, output, version, repoRoot);
    return true;
  }

  private static bool TryReadDeclaredVersion(string repoRoot, out string version)
  {
    version = string.Empty;
    string propsPath = Path.Combine(repoRoot, "Directory.Build.props");
    if (!File.Exists(propsPath))
    {
      string missing = $"Directory.Build.props not found at {Path.GetFullPath(propsPath)}";
      Console.Error.WriteLine(missing);
      return false;
    }

    XDocument document = XDocument.Load(propsPath);
    string? declared = document.Descendants()
        .Where(element => string.Equals(element.Name.LocalName, "Version", StringComparison.Ordinal))
        .Select(element => element.Value.Trim())
        .FirstOrDefault();

    if (string.IsNullOrEmpty(declared))
    {
      Console.Error.WriteLine("<Version> is missing from Directory.Build.props");
      return false;
    }

    version = declared;
    return true;
  }

  private static int RemoveDebugSymbols(string publishDir)
  {
    string[] symbols = Directory.GetFiles(publishDir, "*.pdb", SearchOption.AllDirectories);
    foreach (string symbol in symbols)
    {
      File.Delete(symbol);
    }

    return symbols.Length;
  }

  private static string CreateArchive(string publishDir, string outDir, string version)
  {
    string archive = Path.Combine(outDir, "eThangAgent-" + version + "-" + RuntimeIdentifier + ".zip");
    if (File.Exists(archive))
    {
      File.Delete(archive);
    }

    ZipFile.CreateFromDirectory(publishDir, archive, CompressionLevel.SmallestSize, includeBaseDirectory: false);
    return archive;
  }

  private static string WriteChecksum(string archive, string sha256)
  {
    string checksum = archive + ".sha256";
    WriteManifest(checksum, sha256 + "  " + Path.GetFileName(archive) + "\n");
    return checksum;
  }

  private static string ComputeSha256(string path)
  {
    using FileStream stream = File.OpenRead(path);
    byte[] hash = SHA256.HashData(stream);
    return Convert.ToHexString(hash);
  }

  private static void WriteManifests(string manifestDir, string version, string sha256, string archiveName)
  {
    WriteManifest(Path.Combine(manifestDir, PackageIdentifier + ".yaml"), VersionManifest(version));
    WriteManifest(Path.Combine(manifestDir, PackageIdentifier + ".locale.en-US.yaml"), LocaleManifest(version));
    WriteManifest(Path.Combine(manifestDir, PackageIdentifier + ".installer.yaml"), InstallerManifest(version, sha256, archiveName));
  }

  private static void WriteManifest(string path, string content)
      => File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

  private static string VersionManifest(string version)
  {
    StringBuilder builder = new();
    SchemaHeader(builder, "version");
    Line(builder, string.Empty);
    Line(builder, "PackageIdentifier: " + PackageIdentifier);
    Line(builder, "PackageVersion: " + version);
    Line(builder, "DefaultLocale: en-US");
    Line(builder, "ManifestType: version");
    Line(builder, "ManifestVersion: " + ManifestSchemaVersion);
    return builder.ToString();
  }

  private static string LocaleManifest(string version)
  {
    StringBuilder builder = new();
    SchemaHeader(builder, "defaultLocale");
    Line(builder, string.Empty);
    Line(builder, "PackageIdentifier: " + PackageIdentifier);
    Line(builder, "PackageVersion: " + version);
    Line(builder, "PackageLocale: en-US");
    Line(builder, "Publisher: eThang");
    Line(builder, "PublisherUrl: https://github.com/" + Repository);
    Line(builder, "PublisherSupportUrl: https://github.com/" + Repository + "/issues");
    Line(builder, "PackageName: eThang Agent");
    Line(builder, "PackageUrl: https://github.com/" + Repository);
    Line(builder, "License: MIT");
    Line(builder, "LicenseUrl: https://github.com/" + Repository + "/blob/HEAD/LICENSE");
    Line(builder, "PrivacyUrl: https://github.com/" + Repository + "/blob/HEAD/PRIVACY.md");
    Line(builder, "ShortDescription: An AI agent harness that makes model quality stop mattering.");
    Line(builder, "Tags:");
    Line(builder, "- ai");
    Line(builder, "- agent");
    Line(builder, "- developer-tools");
    Line(builder, "- cli");
    Line(builder, "ManifestType: defaultLocale");
    Line(builder, "ManifestVersion: " + ManifestSchemaVersion);
    return builder.ToString();
  }

  private static string InstallerManifest(string version, string sha256, string archiveName)
  {
    StringBuilder builder = new();
    SchemaHeader(builder, "installer");
    Line(builder, string.Empty);
    Line(builder, "PackageIdentifier: " + PackageIdentifier);
    Line(builder, "PackageVersion: " + version);
    Line(builder, "Platform:");
    Line(builder, "- Windows.Desktop");
    Line(builder, "MinimumOSVersion: 10.0.19041.0");
    Line(builder, "InstallerType: zip");
    Line(builder, "NestedInstallerType: portable");
    Line(builder, "NestedInstallerFiles:");
    Line(builder, "- RelativeFilePath: " + LauncherFileName);
    Line(builder, "  PortableCommandAlias: ethang-agent");
    Line(builder, "Installers:");
    Line(builder, "- Architecture: x64");
    // The launcher resolves the desktop, the hosts and its own assembly from the directory it
    // sits in, so winget adds that directory to PATH instead of symlinking the launcher into
    // %LOCALAPPDATA%\Microsoft\WinGet\Links, where the assembly it needs is not present.
    Line(builder, "  ArchiveBinariesDependOnPath: true");
    Line(builder, "  InstallerUrl: https://github.com/" + Repository + "/releases/download/v" + version + "/" + archiveName);
    Line(builder, "  InstallerSha256: " + sha256);
    Line(builder, "ManifestType: installer");
    Line(builder, "ManifestVersion: " + ManifestSchemaVersion);
    return builder.ToString();
  }

  private static void SchemaHeader(StringBuilder builder, string kind)
      => Line(builder, "# yaml-language-server: $schema=https://aka.ms/winget-manifest." + kind + "." + ManifestSchemaVersion + ".schema.json");

  private static void Line(StringBuilder builder, string value) => _ = builder.Append(value).Append('\n');

  private sealed record Options(string Publish, string Out, string Version, string RepoRoot);
}
