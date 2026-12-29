using System.Xml.Linq;

namespace eThangAgent.CoverageGate;

/// <summary>One project under src/: the assembly name it builds, the framework it targets,
///     and where its Release output lands.</summary>
internal sealed record ProductionAssembly(string Name, string ProjectPath, string Framework, string OutputPath);

/// <summary>Lists the production assemblies the repository builds: every project under src/,
///     named by its AssemblyName element or its project file name. Nothing is listed by name
///     here; the source tree is the whole definition of production code.</summary>
internal static class ProductionAssemblies
{
  public static bool TryList(
      string repositoryRoot,
      out IReadOnlyList<ProductionAssembly> assemblies,
      out string error)
  {
    assemblies = [];
    error = string.Empty;
    string sourceDirectory = Path.Combine(repositoryRoot, "src");
    if (!Directory.Exists(sourceDirectory))
    {
      error = $"production source directory not found: {sourceDirectory}";
      return false;
    }

    string sharedFramework = SharedFramework(repositoryRoot, out error);
    if (error.Length > 0)
    {
      return false;
    }

    List<ProductionAssembly> found = [];
    foreach (string project in Directory.EnumerateFiles(sourceDirectory, "*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
      if (!TryReadProject(project, sharedFramework, out ProductionAssembly assembly, out error))
      {
        return false;
      }

      found.Add(assembly);
    }

    if (found.Count == 0)
    {
      error = $"no production project found under {sourceDirectory}";
      return false;
    }

    assemblies = found;
    return true;
  }

  private static bool TryReadProject(
      string project,
      string sharedFramework,
      out ProductionAssembly assembly,
      out string error)
  {
    assembly = new ProductionAssembly(string.Empty, project, string.Empty, string.Empty);
    error = string.Empty;
    XDocument document;
    try
    {
      document = XDocument.Load(project);
    }
    catch (System.Xml.XmlException exception)
    {
      error = $"production project is not readable: {project}: {exception.Message}";
      return false;
    }

    string name = document.Root?.Descendants("AssemblyName").FirstOrDefault()?.Value
        ?? Path.GetFileNameWithoutExtension(project);
    string framework = document.Root?.Descendants("TargetFramework").FirstOrDefault()?.Value ?? sharedFramework;
    string projectDirectory = Path.GetDirectoryName(project)!;
    string outputPath = Path.Combine(projectDirectory, "bin", "Release", framework, name + ".dll");
    assembly = new ProductionAssembly(name, project, framework, outputPath);
    return true;
  }

  private static string SharedFramework(string repositoryRoot, out string error)
  {
    error = string.Empty;
    string props = Path.Combine(repositoryRoot, "Directory.Build.props");
    if (!File.Exists(props))
    {
      error = $"shared build properties not found: {props}";
      return string.Empty;
    }

    XDocument document;
    try
    {
      document = XDocument.Load(props);
    }
    catch (System.Xml.XmlException exception)
    {
      error = $"shared build properties not readable: {props}: {exception.Message}";
      return string.Empty;
    }

    string framework = document.Root?.Descendants("TargetFramework").FirstOrDefault()?.Value ?? string.Empty;
    if (framework.Length == 0)
    {
      error = $"shared build properties name no TargetFramework: {props}";
    }

    return framework;
  }
}
