using System.Text.RegularExpressions;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>The architecture the constitution states, checked against the project graph: every
///     src project is classified, a domain references only domains and the shared kernel, no
///     domain references the DI container, and an ACL reaches another ACL only through the
///     allowlisted shared-infrastructure edges. The build fails on the domain rules before any
///     test runs (Directory.Build.targets); this file is the whole graph, including the
///     allowlists, and names the offending project and edge.</summary>
public sealed partial class DoctrineTests
{
  /// <summary>The projects that host the harness: they may reference anything.</summary>
  private static readonly string[] HostProjects =
  [
      "eThangAgent.Api", "eThangAgent.ChildHost", "eThangAgent.Cli", "eThangAgent.Composition",
      "eThangAgent.Desktop", "eThangAgent.ComputerUse.Host", "eThangAgent.Lsp.Host",
  ];

  /// <summary>Infrastructure several providers genuinely share - the shared kernel and the
  ///     provider wire plumbing.</summary>
  private static readonly string[] SharedProjects = ["eThangAgent.SharedKernel", "eThangAgent.Provider.Wire"];

  /// <summary>Build-time tooling: an analyzer assembly references no project.</summary>
  private static readonly string[] ToolingProjects = ["eThangAgent.Analyzers"];

  /// <summary>The ACL-to-ACL edges that exist because the target is shared infrastructure: the
  ///     Windows process/registry ACL, and the Roslyn script host the workflow ACL runs scripts
  ///     through. Any other ACL-to-ACL edge is one ACL reaching another ACL's code.</summary>
  private static readonly string[] AllowedAclEdges =
  [
      "eThangAgent.ComputerUse.ACL -> eThangAgent.Windows.ACL",
      "eThangAgent.Lsp.ACL -> eThangAgent.Windows.ACL",
      "eThangAgent.Mcp.ACL -> eThangAgent.Windows.ACL",
      "eThangAgent.Roslyn.ACL -> eThangAgent.Windows.ACL",
      "eThangAgent.Workflow.ACL -> eThangAgent.Roslyn.ACL",
      "eThangAgent.Hook.ACL -> eThangAgent.Roslyn.ACL",
  ];

  /// <summary>The packages a domain may reference: the provider-neutral AI abstractions and
  ///     nothing else. An implementation package in a domain would put the concrete provider,
  ///     transport or storage behind the seam the domain owns.</summary>
  private static readonly string[] AllowedDomainPackages =
  [
      "Microsoft.Extensions.AI",
      "Microsoft.Extensions.AI.Abstractions",
      "Microsoft.Agents.AI",
      "Microsoft.Agents.AI.Abstractions",
  ];

  [GeneratedRegex(@"<ProjectReference\s+Include=""([^""]+)""")]
  private static partial Regex ProjectReferencePattern();

  [GeneratedRegex(@"\binterface\s+(I\w+)")]
  private static partial Regex InterfaceDeclarationPattern();

  [GeneratedRegex(@"\b(?:class|record|struct)\s+\w+[^{;]*?:\s*([^{;]+)")]
  private static partial Regex BaseListPattern();

  [GeneratedRegex(@"InternalsVisibleTo\s+Include=""([^""]+)""")]
  private static partial Regex InternalsVisibleToPattern();

  private static string KindOf(string project) => project switch
  {
    _ when project.EndsWith(".Domain", StringComparison.Ordinal) => "domain",
    _ when project.EndsWith(".ACL", StringComparison.Ordinal) => "acl",
    _ when project.EndsWith(".Application", StringComparison.Ordinal) => "application",
    _ when project.EndsWith(".Infrastructure", StringComparison.Ordinal) => "infrastructure",
    _ when HostProjects.Contains(project) => "host",
    _ when SharedProjects.Contains(project) => "shared",
    _ when ToolingProjects.Contains(project) => "tooling",
    _ => "unclassified",
  };

  private static (string Name, string[] References, string[] Packages) ReadProject(string file)
  {
    string text = File.ReadAllText(file);
    string[] references = [.. ProjectReferencePattern().Matches(text)
          .Select(match => Path.GetFileNameWithoutExtension(match.Groups[1].Value.Replace('\\', '/')))];
    string[] packages = [.. PackageReferencePattern().Matches(text).Select(match => match.Groups[1].Value)];
    return (Path.GetFileNameWithoutExtension(file), references, packages);
  }

  private static (string Name, string[] References, string[] Packages)[] SrcProjects()
      => [.. ProjectFiles("src").Select(ReadProject).OrderBy(project => project.Name, StringComparer.Ordinal)];

  /// <summary>A new project is a domain, an ACL, an application, an infrastructure, or one of the
  ///     named hosts, shared projects and tooling. Anything else fails until it is classified, so
  ///     the three rules below cannot be bypassed by a project whose name fits no pattern.</summary>
  [Fact]
  public void Architecture_EverySrcProjectIsClassified()
  {
    List<string> unclassified = [.. SrcProjects().Select(project => project.Name)
          .Where(name => KindOf(name) == "unclassified")];

    Assert.True(unclassified.Count == 0,
        "an unclassified src project (name it *.Domain, *.ACL, *.Application, *.Infrastructure, "
        + "or add it to the host, shared or tooling list): " + string.Join(", ", unclassified));
  }

  /// <summary>A domain references other domains and the shared kernel, and nothing else: an ACL,
  ///     a host, an application or an infrastructure project is a layer the domain must not know
  ///     exists.</summary>
  [Fact]
  public void Architecture_DomainsReferenceOnlyDomainsAndTheSharedKernel()
  {
    List<string> violations = [];
    foreach ((string name, string[] references, _) in SrcProjects().Where(p => KindOf(p.Name) == "domain"))
    {
      foreach (string reference in references)
      {
        bool allowed = KindOf(reference) == "domain" || SharedProjects.Contains(reference);
        if (!allowed)
        {
          violations.Add(name + " -> " + reference + " (" + KindOf(reference) + ")");
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a domain referencing something other than a domain or the shared kernel: " + string.Join(", ", violations));
  }

  /// <summary>The DI container is wired at the composition root and nowhere else: a domain
  ///     depends on interfaces it owns, never on the container that resolves them.</summary>
  [Fact]
  public void Architecture_DomainsNeverReferenceTheDiContainer()
  {
    const string Container = "Microsoft.Extensions.DependencyInjection";
    List<string> violations = [];
    foreach ((string name, _, string[] packages) in SrcProjects().Where(p => KindOf(p.Name) == "domain"))
    {
      violations.AddRange(packages
          .Where(package => package.Equals(Container, StringComparison.Ordinal)
              || package.StartsWith(Container + ".", StringComparison.Ordinal))
          .Select(package => name + " references " + package));
    }

    Assert.True(violations.Count == 0,
        "a domain referencing the DI container: " + string.Join(", ", violations));
  }

  /// <summary>ACLs share no domain code with each other: an ACL reaches another ACL only through
  ///     the allowlisted shared-infrastructure edges, and every ACL may use the shared kernel and
  ///     the provider wire plumbing.</summary>
  [Fact]
  public void Architecture_AclsReachAnotherAclOnlyThroughTheAllowlistedSharedInfrastructure()
  {
    List<string> violations = [];
    foreach ((string name, string[] references, _) in SrcProjects().Where(p => KindOf(p.Name) == "acl"))
    {
      foreach (string reference in references.Where(r => KindOf(r) == "acl"))
      {
        string edge = name + " -> " + reference;
        if (!AllowedAclEdges.Contains(edge, StringComparer.Ordinal))
        {
          violations.Add(edge);
        }
      }
    }

    Assert.True(violations.Count == 0,
        "an ACL reaching another ACL outside the shared-infrastructure allowlist: " + string.Join(", ", violations));
  }

  /// <summary>The analyzer assembly is tooling, not a layer: it references no project, so it
  ///     cannot depend on the code it analyzes.</summary>
  [Fact]
  public void Architecture_AnalyzersReferenceNoProject()
  {
    List<string> violations = [.. SrcProjects().Where(p => KindOf(p.Name) == "tooling")
          .SelectMany(p => p.References.Select(r => p.Name + " -> " + r))];

    Assert.True(violations.Count == 0,
        "a tooling project referencing another project: " + string.Join(", ", violations));
  }

  /// <summary>A domain references the provider-neutral AI abstractions and nothing else: an
  ///     implementation package in a domain would put the concrete provider, transport or
  ///     storage behind the seam the domain owns.</summary>
  [Fact]
  public void Architecture_DomainPackagesAreProviderNeutral()
  {
    List<string> violations = [];
    foreach ((string name, _, string[] packages) in SrcProjects().Where(p => KindOf(p.Name) == "domain"))
    {
      violations.AddRange(packages
          .Where(package => !AllowedDomainPackages.Contains(package, StringComparer.Ordinal))
          .Select(package => name + " references " + package));
    }

    Assert.True(violations.Count == 0,
        "a domain referencing a package outside the provider-neutral allowlist: " + string.Join(", ", violations));
  }

  /// <summary>Every ACL implements at least one interface the domain side owns - a *.Domain
  ///     project or the shared kernel. The seam is the domain's and the ACL is the implementation
  ///     behind it; a project that implements no domain contract is not an ACL.</summary>
  [Fact]
  public void Architecture_EveryAclImplementsAnInterfaceTheDomainOwns()
  {
    HashSet<string> owned = [];
    string[] domainSide = [.. Directory.EnumerateDirectories(Path.Combine(RepoRoot(), "src"))
        .Select(directory => Path.GetFileName(directory))
        .Where(name => name.EndsWith(".Domain", StringComparison.Ordinal)
            || name.Equals("eThangAgent.SharedKernel", StringComparison.Ordinal))];
    foreach (string project in domainSide)
    {
      foreach (string file in SourceFiles("src", project))
      {
        foreach (Match match in InterfaceDeclarationPattern().Matches(File.ReadAllText(file)))
        {
          _ = owned.Add(match.Groups[1].Value);
        }
      }
    }

    List<string> violations = [];
    foreach ((string name, _, _) in SrcProjects().Where(p => KindOf(p.Name) == "acl"))
    {
      bool implements = SourceFiles("src", name).Any(file =>
          BaseListPattern().Matches(File.ReadAllText(file))
              .Select(match => match.Groups[1].Value)
              .Any(list => list.Split([',', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
                  .Any(token => !token.Contains('<', StringComparison.Ordinal) && owned.Contains(token))));
      if (!implements)
      {
        violations.Add(name);
      }
    }

    Assert.True(violations.Count == 0,
        "an ACL implementing no interface the domain owns: " + string.Join(", ", violations));
  }

  /// <summary>A domain opens its internals to test projects and to nothing else: another
  ///     production project reaching into a domain's internals is the domain contract bypassed.</summary>
  [Fact]
  public void Architecture_DomainsGrantInternalsVisibleToOnlyToTestProjects()
  {
    HashSet<string> testProjects = [.. Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests"), "*.csproj",
        SearchOption.AllDirectories).Select(file => Path.GetFileNameWithoutExtension(file))];

    List<string> violations = [];
    foreach (string project in ProjectFiles("src").Where(p => p.EndsWith(".Domain.csproj", StringComparison.Ordinal)))
    {
      string name = Path.GetFileNameWithoutExtension(project);
      foreach (Match match in InternalsVisibleToPattern().Matches(File.ReadAllText(project)))
      {
        string target = match.Groups[1].Value;
        if (!testProjects.Contains(target))
        {
          violations.Add(name + " -> " + target);
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a domain granting InternalsVisibleTo outside a test project: " + string.Join(", ", violations));
  }
}
