namespace eThangAgent.Desktop.Tests;

/// <summary>The application manifest.
///     <para>WINDOWS NEEDS THE SUPPORTED OS LIST BEFORE A NATIVE CHILD WINDOW CAN BE CREATED,
///     and the workspace UI's WebView attaches through one. Without the manifest the process
///     is shimmed to an older Windows version and the window creation fails with an
///     InvalidOperationException at the moment the tab is opened.</para></summary>
public sealed class ApplicationManifestTests
{
  /// <summary>The manifest declares the OS versions the process supports.</summary>
  [Fact]
  public void Manifest_DeclaresASupportedOsList()
  {
    string manifest = File.ReadAllText(Path.Combine(DesktopDirectory(), "app.manifest"));

    Assert.Contains("urn:schemas-microsoft-com:compatibility.v1", manifest,
        StringComparison.Ordinal);
    Assert.Contains("supportedOS", manifest, StringComparison.Ordinal);
    Assert.Contains("8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a", manifest,
        StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>The project embeds it, so the built executable carries it.</summary>
  [Fact]
  public void Project_EmbedsTheManifest()
  {
    string project = File.ReadAllText(
        Path.Combine(DesktopDirectory(), "eThangAgent.Desktop.csproj"));

    Assert.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", project,
        StringComparison.Ordinal);
  }

  /// <summary>The desktop project's directory, found by walking up to the repository root.
  ///     </summary>
  /// <returns>The absolute path of the desktop project.</returns>
  private static string DesktopDirectory()
  {
    DirectoryInfo? directory = new(AppContext.BaseDirectory);
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "eThangAgent.slnx")))
    {
      directory = directory.Parent;
    }

    Assert.NotNull(directory);
    return Path.Combine(directory.FullName, "src", "eThangAgent.Desktop");
  }
}
