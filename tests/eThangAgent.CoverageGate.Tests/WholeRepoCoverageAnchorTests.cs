using System.Reflection;
using CsCheck;

namespace eThangAgent.CoverageGate.Tests;

/// <summary>The property run measures the whole repository: this anchor loads every production
///     assembly the solution builds into the property test host, so the coverage report names
///     every production source file and the gate divides by the whole repo. The set of
///     assemblies is discovered from src/ at run time, never listed.</summary>
[Trait("Category", "Property")]
public sealed class WholeRepoCoverageAnchorTests
{
  [Fact]
  public void EveryProductionAssembly_LoadsFromItsReleaseOutput()
  {
    IReadOnlyList<ProductionAssembly> assemblies = Discover();
    Assert.NotEmpty(assemblies);
    foreach (ProductionAssembly assembly in assemblies)
    {
      LoadAssembly(assembly);
    }
  }

  [Fact]
  public void SampledProductionAssemblies_AlwaysLoad()
  {
    IReadOnlyList<ProductionAssembly> assemblies = Discover();
    Assert.NotEmpty(assemblies);
    Gen.Int[0, assemblies.Count - 1].Sample(
        index => LoadAssembly(assemblies[index]),
        iter: 100);
  }

  private static void LoadAssembly(ProductionAssembly assembly)
  {
    if (AlreadyLoaded(assembly.Name))
    {
      return;
    }

    Assert.True(File.Exists(assembly.OutputPath), $"production assembly not built: {assembly.Name}: {assembly.OutputPath}");
    _ = Assembly.LoadFrom(assembly.OutputPath);
  }

  private static bool AlreadyLoaded(string name) =>
      AppDomain.CurrentDomain.GetAssemblies()
          .Any(assembly => string.Equals(assembly.GetName().Name, name, StringComparison.Ordinal));

  private static IReadOnlyList<ProductionAssembly> Discover()
  {
    string root = AppContext.BaseDirectory;
    while (!File.Exists(Path.Combine(root, "eThangAgent.slnx")))
    {
      root = Path.GetDirectoryName(root)
          ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    Assert.True(
        ProductionAssemblies.TryList(root, out IReadOnlyList<ProductionAssembly> assemblies, out string error),
        error);
    return assemblies;
  }
}
