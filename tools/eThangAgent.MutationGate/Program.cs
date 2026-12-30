using System.Globalization;
using System.Text.Json;

namespace eThangAgent.MutationGate;

/// <summary>Plans the mutation matrix one run mutates: the projects the change touches, each
///     paired with the test project directory Stryker runs from.</summary>
internal static class Program
{
  private const string Usage =
      "usage: eThangAgent.MutationGate --plan <repository-root> [--changed-files <file>]";

  private static readonly JsonSerializerOptions MatrixJson = new()
  {
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  private static int Main(string[] args)
  {
    if (!TryParse(args, out string planRoot, out string changedFiles))
    {
      Console.Error.WriteLine(Usage);
      return 2;
    }

    IReadOnlyCollection<string>? changed = null;
    if (changedFiles.Length > 0)
    {
      if (!File.Exists(changedFiles))
      {
        Console.Error.WriteLine($"changed files list not found: {changedFiles}");
        return 1;
      }

      changed = [.. File.ReadAllLines(changedFiles).Where(line => !string.IsNullOrWhiteSpace(line))];
    }

    if (!MutationPlan.TryBuild(planRoot, changed, out IReadOnlyList<MutationTarget> targets,
        out IReadOnlyList<string> uncovered, out string error))
    {
      Console.Error.WriteLine(error);
      return 1;
    }

    MatrixFile matrix = new([.. targets.Select(target => new MatrixEntry(target.Project, target.TestDirectory))]);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"count={targets.Count}"));
    Console.WriteLine("matrix=" + JsonSerializer.Serialize(matrix, MatrixJson));
    Console.WriteLine("uncovered=" + string.Join(",", uncovered));
    return 0;
  }

  private static bool TryParse(string[] args, out string planRoot, out string changedFiles)
  {
    planRoot = string.Empty;
    changedFiles = string.Empty;
    int index = 0;
    while (index < args.Length)
    {
      bool hasValue = index + 1 < args.Length;
      switch (args[index])
      {
        case "--plan" when hasValue:
          planRoot = args[index + 1];
          index += 2;
          break;
        case "--changed-files" when hasValue:
          changedFiles = args[index + 1];
          index += 2;
          break;
        default:
          return false;
      }
    }

    return planRoot.Length > 0;
  }

  private sealed record MatrixFile(IReadOnlyList<MatrixEntry> Include);

  private sealed record MatrixEntry(string Project, string TestDirectory);
}
