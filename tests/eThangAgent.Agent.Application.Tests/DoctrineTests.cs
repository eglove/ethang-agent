using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using eThangAgent.TestSupport;
using YamlDotNet.RepresentationModel;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>Doctrine tests (R5): architecture rules that span projects and therefore
///     live in no single domain's test suite. Source-level scans walk the repository
///     from the test assembly's location (the same discovery the ChildHost E2E uses);
///     every failure names the offending file so a violation is actionable.</summary>
public sealed partial class DoctrineTests
{
  private static string RepoRoot()
  {
    DirectoryInfo? dir = new(typeof(DoctrineTests).Assembly.Location);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "eThangAgent.slnx")))
    {
      dir = dir.Parent;
    }

    return dir!.FullName;
  }

  private static string[] SourceFiles(params string[] parts)
  {
    string path = Path.Combine([.. new[] { RepoRoot() }, .. parts]);
    return [.. Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains("obj", StringComparison.Ordinal) && !f.Contains("bin", StringComparison.Ordinal))];
  }

  [GeneratedRegex(@"Thread\.Sleep|Task\.Delay")]
  private static partial Regex TimedWaitPattern();

  [GeneratedRegex(@"github\.event_name\s*==\s*'([^']+)'", RegexOptions.CultureInvariant)]
  private static partial Regex EventNameEquality();

  [GeneratedRegex(@"github\.event_name\s*!=\s*'([^']+)'", RegexOptions.CultureInvariant)]
  private static partial Regex EventNameInequality();

  [GeneratedRegex(@"'--threshold-high',\s*(?<value>[^\r\n]+)", RegexOptions.CultureInvariant)]
  private static partial Regex ThresholdHighPattern();

  [GeneratedRegex(@"STRYKER_HIGH=\$\(\[math\]::Max\([^)]*\$minimum\)\)", RegexOptions.CultureInvariant)]
  private static partial Regex DerivedThresholdHighPattern();

  [GeneratedRegex(@"using\s+eThangAgent\.Transport|eThangAgent\.Transport\.ACL")]
  private static partial Regex TransportReferencePattern();

  // The capabilities a domain reaches only through the seam it owns: starting a process, mutating
  // the file system, loading or compiling code, opening an HTTP connection, and native interop.
  // Each pattern requires the call or attribute shape, so prose that names an API is not a hit.
  [GeneratedRegex(@"\bProcess\s*\.\s*Start\s*\(|\bProcessStartInfo\b|\bAssembly\s*\.\s*Load\w*\s*\(|\bCSharpCompilation\b|\bCSharpScript\b|\bActivator\s*\.\s*CreateInstance\b|\bHttpClient\b|\bWebClient\b|\bHttpRequestMessage\b|\[\s*(?:DllImport|LibraryImport)(?:Attribute)?\b|\bFile\s*\.\s*(?:WriteAll\w*|AppendAll\w*|Create\w*|Delete|Move|Copy|Replace|SetAttributes)\s*\(|\bDirectory\s*\.\s*(?:CreateDirectory|Delete|Move)\s*\(")]
  private static partial Regex CapabilityCallPattern();

  [GeneratedRegex(@"\bFile\s*\.\s*(?:WriteAll\w*|AppendAll\w*|Create\w*|Delete|Move|Copy|Replace|SetAttributes)\s*\(|\bDirectory\s*\.\s*(?:CreateDirectory|Delete|Move)\s*\(")]
  private static partial Regex FileMutationPattern();

  [GeneratedRegex(@"ListRecentAsync|CountKindForAgentAsync")]
  private static partial Regex AuditReadPattern();

  [GeneratedRegex(@"Assert\.Skip\w*\s*\(")]
  private static partial Regex SkipCallPattern();

  [GeneratedRegex(@"Trait\s*\(\s*""Category""\s*,\s*""Process""\s*\)")]
  private static partial Regex ProcessTraitPattern();

  [GeneratedRegex(@"Trait\s*\(\s*""Category""\s*,\s*""OptIn""\s*\)")]
  private static partial Regex OptInTraitPattern();

  [GeneratedRegex(@"Trait\s*\(\s*""Category""\s*,\s*""LatencyContract""\s*\)")]
  private static partial Regex LatencyContractTraitPattern();

  [GeneratedRegex(@"Assert\.\w+\s*\([^;]*?\.Elapsed\s*<=")]
  private static partial Regex ElapsedAssertionPattern();

  [GeneratedRegex(@"Path\.GetTempPath\(\)|Directory\.CreateTempSubdirectory\(")]
  private static partial Regex AmbientTempPattern();

  // A process started with dotnet as its file name: a fixture build the tests run for themselves.
  [GeneratedRegex(@"\bnew\s+(?:ProcessStartInfo\s*)?\(\s*""dotnet""")]
  private static partial Regex DotnetProcessPattern();

  [GeneratedRegex(@"Environment\.SetEnvironmentVariable\s*\(\s*""ETHANG_AGENT_DB""")]
  private static partial Regex DatabaseGlobalWritePattern();

  [GeneratedRegex(@":\s*SessionOwningTest\b")]
  private static partial Regex SessionOwningDerivationPattern();

  [GeneratedRegex(@"SetCurrentDirectory\s*\(|Environment\.CurrentDirectory\s*=")]
  private static partial Regex WorkingDirectoryWritePattern();

  [GeneratedRegex(@"\[Collection\(""")]
  private static partial Regex CollectionAttributePattern();

  [GeneratedRegex("<Project\\s+Path=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
  private static partial Regex SolutionProjectPattern();

  [GeneratedRegex(@":\s*IImageStore\b")]
  private static partial Regex ImageStoreImplementationPattern();

  [GeneratedRegex(@"new\s+(?:[A-Za-z_]\w*\.)*DispatcherTimer\b|DispatcherTimer\??\s+[A-Za-z_]\w*\s*[=;]")]
  private static partial Regex DispatcherTimerCreationPattern();

  [GeneratedRegex(@"\b([A-Z][A-Za-z0-9_]*)\s*\(")]
  private static partial Regex MethodCallPattern();

  // A data: URL being BUILT: 'data:' and the ';base64' marker on one line. Deliberately loose
  // about what sits between them (an interpolated media type, a concatenation, a literal), and
  // deliberately not matched by the ';base64,' constant alone, which builds nothing.
  [GeneratedRegex(@"\bnew\s+AppDatabase\s*\(([^)]*)\)")]
  private static partial Regex AppDatabaseConstructionPattern();

  [GeneratedRegex(@"data:.*;base64")]
  private static partial Regex DataUrlPattern();

  /// <summary>The projects a solution filter keeps, as the filter file spells them.</summary>
  private static string[] FilterProjects(string filterPath)
  {
    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), filterPath)));
    return [.. document.RootElement.GetProperty("solution").GetProperty("projects")
        .EnumerateArray()
        .Select(project => project.GetString()!.Replace('\\', '/'))];
  }

  /// <summary>R5.1: no NEW polling. Wait idioms are event-driven (WhenSettledAsync,
  ///     push delivery); timed waits appear only in the named allowlist — the
  ///     watchdog's bounded settle poll, transport/retry ACLs owning real backoff
  ///     behind an injected delay seam, and the remote supervisor's bounded host
  ///     startup handshake. The ComputerUse broker ACL and the native broker Host join
  ///     the same allowlist: the ACL's spec 1.3 cold-start backoff schedule and one
  ///     restart backoff after a lost connection, the broker's bounded clipboard-sequence
  ///     consumption poll, and hold_key's one-shot key-up schedule. Anything else fails
  ///     the doctrine.</summary>
  [Fact]
  public void NoNewPolling_TimedWaits_AppearOnlyInAllowlistedFiles()
  {
    string[] allowlist =
    [
        "src/eThangAgent.Agent.Application/AgentWatchdog.cs",
        "src/eThangAgent.Composition/RemoteHostSupervisor.cs",
        "src/eThangAgent.ChildHost/Program.cs", // bounded accept-retry backoff
        "src/eThangAgent.OpenRouter.ACL/OpenRouterModelProvider.cs",
        "src/eThangAgent.Agent.Domain/TurnRetryPolicy.cs", // the turn's transient-fault backoff, awaited through AgentOptions.TurnRetryDelay
        "src/eThangAgent.ComputerUse.ACL/BrokerSupervisor.cs", // ONE bounded restart backoff after a lost broker connection (transport/retry ACL)
        "src/eThangAgent.ComputerUse.ACL/NotReadyPolicy.cs", // production half of the INotReadyDelayer seam - the spec 1.3 cold-start backoff schedule
        "src/eThangAgent.ComputerUse.Host/ClipboardPaster.cs", // native broker process: bounded clipboard-sequence consumption poll
        "src/eThangAgent.ComputerUse.Host/InputDispatch.cs", // native broker process: hold_key's one-shot key-up schedule, not a poll
        "src/eThangAgent.ComputerUse.Host/UiaElementOps.cs", // native broker process: the bounded set_value read-back settle window - UIA publishes no event for a Value write landing, so the read-back is the only evidence and the poll is how it is observed
        "src/eThangAgent.ComputerUse.Host/WgcWindowCapture.cs", // native broker process: the one-shot bounded wait for a Windows.Graphics.Capture frame pool to deliver its first frame, which the pool does on its own schedule
        "src/eThangAgent.Composition/SkillDirectoryWatcher.cs", // spec #26: the sweep is the NAMED polling fallback for hot reload (FSW misses buffer overflows and atomic-save renames); the debounce is an event-burst coalesce, not a poll
        "src/eThangAgent.Composition/WorkflowDirectoryWatcher.cs", // the same named fallback over the workflow directories: the sweep catches what the FSW misses, and the debounce coalesces an event burst into one catalog scan
        "src/eThangAgent.Desktop/ViewModels/GitBranchWatcher.cs", // the debounce is an event-burst coalesce over FSW .git writes (one query per git gesture), not a poll — the SkillDirectoryWatcher precedent
        "src/eThangAgent.Desktop/ViewModels/GitViewViewModel.cs", // same shape over the WORKSPACE ROOT: the debounce coalesces an FSW write burst into one git query, so a build or a multi-file save is one refresh, not one per file — never a poll
        "src/eThangAgent.Desktop/ViewModels/FilesViewViewModel.cs", // same shape over the WORKSPACE ROOT: the debounce coalesces an FSW write burst into one tree refresh, and the search debounce coalesces a typing burst into one search — never a poll
        "src/eThangAgent.Desktop/ViewModels/WorkspaceUiViewModel.cs", // the debounce is an event-burst coalesce over FSW writes to the UI's source: one compile per burst, never a poll
        "src/eThangAgent.FileSystem.ACL/WorkspaceFileWatcher.cs", // issue #348: the debounce is an event-burst coalesce over FSW writes (one pass per burst), not a poll — the SkillDirectoryWatcher precedent
    ];

    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      if (TimedWaitPattern().IsMatch(File.ReadAllText(file)))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "timed waits outside the polling allowlist: " + string.Join(", ", violations));
  }

  /// <summary>R5.2: the Agent Domain never references the Transport ACL. Process
  ///     independence rides the domain's IAgentRuntime seam; the domain must not
  ///     know the wire, the pipe, or the host executable exist.</summary>
  [Fact]
  public void AgentDomain_NeverReferencesTransportAcl()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("src", "eThangAgent.Agent.Domain"))
    {
      if (TransportReferencePattern().IsMatch(File.ReadAllText(file)))
      {
        violations.Add(Path.GetFileName(file));
      }
    }

    Assert.True(violations.Count == 0,
        "Agent Domain files referencing the Transport ACL: " + string.Join(", ", violations));
  }

  /// <summary>The model is the untrusted input in this harness: a tool argument, a workspace file,
  ///     a fetched page, an MCP response, a skill body and a .ethang/ui source file all reach the
  ///     code, and the security property is that none of them reaches a capability the domain did
  ///     not grant. A domain reaches a capability through the seam it owns - a process through the
  ///     shell ACL, a file mutation through the file-system ACL, code loading through the Roslyn
  ///     ACL, HTTP through the web ACL - and never by calling the platform API itself, because
  ///     the seam is where the workspace confinement and the grant check live.</summary>
  [Fact]
  public void Domains_NeverReachCapabilityApis()
  {
    string[] domainProjects = [.. Directory.EnumerateDirectories(Path.Combine(RepoRoot(), "src"))
        .Select(directory => Path.GetFileName(directory))
        .Where(name => name.EndsWith(".Domain", StringComparison.Ordinal)
            || name.EndsWith(".Application", StringComparison.Ordinal)
            || name.EndsWith("SharedKernel", StringComparison.Ordinal))];

    List<string> violations = [];
    foreach (string project in domainProjects)
    {
      foreach (string file in SourceFiles("src", project))
      {
        string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
        foreach (string line in File.ReadAllLines(file))
        {
          if (IsComment(line))
          {
            continue;
          }

          Match match = CapabilityCallPattern().Match(line);
          if (match.Success)
          {
            violations.Add(relative + " reaches " + match.Value);
          }
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a domain reaching a capability API directly instead of through the ACL that owns it: "
        + string.Join(", ", violations));
  }

  /// <summary>The harness adds nothing to the user's machine outside its own database: file and
  ///     directory mutation appears only in the files that legitimately write - the workspace
  ///     file system ACL, the app database, the language-server and toolchain installers, the
  ///     broker launcher, the document writers and the composition that supervises them. A new
  ///     writer is a new artifact on a user's disk, so it must be named here.</summary>
  [Fact]
  public void Artifacts_FileMutationAppearsOnlyInAllowlistedFiles()
  {
    string[] allowlist =
    [
        "src/eThangAgent.Composition/ILanguageServerInstaller.cs",
        "src/eThangAgent.Composition/RemoteHostSupervisor.cs",
        "src/eThangAgent.ComputerUse.Host/BrokerLauncher.cs",
        "src/eThangAgent.FileSystem.ACL/DirectFileSystemAccess.cs",
        "src/eThangAgent.FileSystem.ACL/DirectGitAccess.cs",
        "src/eThangAgent.FileSystem.ACL/GitSkillRegistryAccess.cs",
        "src/eThangAgent.FileSystem.ACL/GitWorktreeAccess.cs",
        "src/eThangAgent.FileSystem.ACL/SessionImageStore.cs",
        "src/eThangAgent.Lsp.ACL/LspArchiveInstallStrategy.cs",
        "src/eThangAgent.Lsp.ACL/LspNuGetInstallStrategy.cs",
        "src/eThangAgent.Lsp.ACL/LspToolchainInstallStrategy.cs",
        "src/eThangAgent.PDF.ACL/PdfManipulator.cs",
        "src/eThangAgent.Presentation.ACL/DirectPptxAccess.cs",
        "src/eThangAgent.Presentation.ACL/PptxComments.cs",
        "src/eThangAgent.Presentation.ACL/PptxDeckBuilder.cs",
        "src/eThangAgent.Storage.ACL/AppDatabase.cs",
    ];

    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      if (File.ReadAllLines(file).Any(line => !IsComment(line) && FileMutationPattern().IsMatch(line)))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "a file or directory mutation outside the artifact allowlist (the harness writes nothing "
        + "outside its database and the workspace files the user asked for): " + string.Join(", ", violations));
  }
  /// <summary>R5.3: audit is not state. Decision makers never read the audit trail to
  ///     decide — the one designed exception is attempt derivation (counting
  ///     RetrySpawned/RetryDeferred rows the watchdog itself wrote, because attempts are
  ///     DERIVED from audit rows rather than stored). The runtime, spawner,
  ///     orphan repair, and grant enforcement never touch watchdog_events at all:
  ///     enforcement is never informed by audit.</summary>
  [Fact]
  public void AuditNotState_EnforcementPathsNeverReadWatchdogEvents()
  {
    string[] files =
    [
        "src/eThangAgent.Agent.Infrastructure/InProcessAgentRuntime.cs",
        "src/eThangAgent.Agent.Domain/AgentRunLoop.cs",
        "src/eThangAgent.Agent.Application/OrphanRepairHandler.cs",
        "src/eThangAgent.Agent.Domain/FilteredToolRegistry.cs",
    ];

    List<string> violations = [];
    foreach (string relative in files)
    {
      if (AuditReadPattern().IsMatch(File.ReadAllText(Path.Combine(RepoRoot(), relative))))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "enforcement/runtime paths reading the audit trail (audit is a record, never a state source): "
        + string.Join(", ", violations));
  }

  /// <summary>Issue #366: a test that does not run is not a test. Every test either runs or is
  ///     deleted; the one exception is an opt-in test, which is marked by its class-level
  ///     <c>Category=OptIn</c> trait and skipped through <c>OptInTest.SkipUnlessEnabled</c>, so the
  ///     skip names the switch that turns it on and the default run reports it as a skip rather
  ///     than a silent pass.</summary>
  [Fact]
  public void NoSkippedTests_EveryTestRunsOrIsDeleted()
  {
    // The helper is where the one permitted skip lives; it is not a test file.
    string[] allowlist = ["tests/eThangAgent.TestSupport/OptInTest.cs"];

    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      string text = File.ReadAllText(file);
      if (SkipCallPattern().IsMatch(text) && !OptInTraitPattern().IsMatch(text))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "tests skipped without an opt-in trait (a test either runs or is deleted; an opt-in test carries "
        + "[Trait(\"Category\", \"OptIn\")] and skips through OptInTest.SkipUnlessEnabled): "
        + string.Join(", ", violations));
  }

  /// <summary>Issue #366: a wall-clock bound is a CEILING, not a latency contract. Under full-suite
  ///     load the machine is saturated by the suite's own child-host processes, so a bound tuned to
  ///     an idle machine expires before the work settles and the assertion proves nothing about the
  ///     code. Ceilings have one source of truth (<c>TestCeiling</c> in Tests.Shared); a test that
  ///     genuinely measures latency declares it with <c>Category=LatencyContract</c>.
  ///     <para>Issue #378: the rule is enforced for the SHAPE, not for one spelling of it, and the
  ///     enforcement is the <c>TimedWaitAnalyzer</c> - a Roslyn analyzer that walks the semantic model,
  ///     so a deadline held in a local, a raced delay, a cancellation timeout and a fixed sleep are
  ///     all caught by what they do rather than by how they are written. What remains here is the one
  ///     rule a source scan can still answer: an assertion that measures elapsed time AT ALL, which is
  ///     a latency contract however the wait was bounded.</para></summary>
  [Fact]
  public void NoElapsedTimeAssertions_ALatencyContractIsDeclared()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string text = File.ReadAllText(file);
      if (LatencyContractTraitPattern().IsMatch(text))
      {
        continue;
      }

      if (ElapsedAssertionPattern().IsMatch(text))
      {
        violations.Add(Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/') + " (asserts elapsed time)");
      }
    }

    Assert.True(violations.Count == 0,
        "an assertion measuring elapsed time outside a declared latency contract (mark the class "
        + "[Trait(\"Category\", \"LatencyContract\")] when latency IS the contract): "
        + string.Join(", ", violations));
  }

  /// <summary>Issue #371: a test's scratch state lives under the run's temp root, never in the
  ///     ambient temp directory. A test that reads the ambient directory directly creates debris
  ///     the run cannot sweep: it is indistinguishable from every other process's, so the one
  ///     recursive delete at teardown cannot reach it and nothing else ever reclaims it. The
  ///     measured cost of that habit was 242,000 files and 58 GB in one machine's temp directory,
  ///     with every failed cleanup swallowed by a bare catch.</summary>
  [Fact]
  public void NoAmbientTemp_EveryScratchPathLivesUnderTheRunRoot()
  {
    // The root is the one place the ambient directory is read.
    string[] allowlist = ["tests/eThangAgent.TestSupport/TestTempRoot.cs"];

    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      if (AmbientTempPattern().IsMatch(File.ReadAllText(file)))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "tests reading the ambient temp directory instead of the run root (use TestTempRoot.Root "
        + "for a path and TestTempRoot.CreateDirectory for a directory): " + string.Join(", ", violations));
  }

  /// <summary>A fixture build runs outside the coverage session. dotnet-coverage configures its
  ///     profiler through environment variables every child process inherits, so a build a test
  ///     starts is instrumented: the compiler loads the repository's analyzers and reports them
  ///     under the line numbering of the configuration it built. A Debug build's sequence points
  ///     differ from the Release build the tests run against, the merged report counts both, and
  ///     the file's coverage collapses against a line count no test could reach. The one place
  ///     that starts a build is FixtureBuild, which strips the profiler's environment.</summary>
  [Fact]
  public void FixtureBuilds_RunOutsideTheCoverageSession()
  {
    string[] allowlist = ["tests/eThangAgent.TestSupport/FixtureBuild.cs"];

    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      if (DotnetProcessPattern().IsMatch(File.ReadAllText(file)))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "tests starting a dotnet process directly instead of FixtureBuild.Run, which keeps a "
        + "fixture build out of the coverage report: " + string.Join(", ", violations));
  }

  /// <summary>Issue #370: the suite runs as three commands - the batch filter plus the two heavyweight
  ///     projects on their own - so a test project that joins the solution must join exactly one of
  ///     them. A project in none of the three is a project whose tests never run, and a project in two
  ///     is a project that runs twice.</summary>
  [Fact]
  public void TestProjects_AreEachRunByExactlyOneOfTheDocumentedCommands()
  {
    string[] heavyweight =
    [
      "tests/eThangAgent.Composition.Tests/eThangAgent.Composition.Tests.csproj",
      "tests/eThangAgent.Storage.ACL.Tests/eThangAgent.Storage.ACL.Tests.csproj",
    ];

    string[] inSolution = [.. SolutionProjectPattern()
        .Matches(File.ReadAllText(Path.Combine(RepoRoot(), "eThangAgent.slnx")))
        .Select(match => match.Groups[1].Value.Replace('\\', '/'))
        .Where(path => path.StartsWith("tests/", StringComparison.Ordinal)
            && path.EndsWith(".Tests.csproj", StringComparison.Ordinal))];
    string[] inBatch = FilterProjects("eThangAgent.Batch.slnf");

    List<string> violations = [];
    foreach (string project in inSolution)
    {
      int commands = (inBatch.Contains(project) ? 1 : 0) + (heavyweight.Contains(project) ? 1 : 0);
      if (commands != 1)
      {
        violations.Add(project + " (" + (commands == 0 ? "no command runs it" : "run by more than one command") + ")");
      }
    }

    Assert.True(violations.Count == 0,
        "test projects not covered by exactly one documented command (add it to eThangAgent.Batch.slnf, "
        + "or to the heavyweight list in this test and the README): " + string.Join(", ", violations));
  }


  /// <summary>Issue #373: the fast tier is only as trustworthy as its boundary. A test that
  ///     starts a process, opens a listener, or builds a composed container carries
  ///     <c>Category=Process</c>; a test that carries the trait does one of those things. The
  ///     marker list below is what "does one of those things" MEANS in this repository - the
  ///     real child host, the language-server daemon and its pipe client, a stub MCP or
  ///     computer-use host, a mock HTTP server, a real shell, and the composed-container
  ///     helpers - and it is checked in both directions, because a trait that is missing
  ///     leaks work into the fast loop and a trait that is unearned takes a test out of it.
  ///     <para>Both directions matter for the same reason: the fast command is a NEGATIVE
  ///     filter (<c>--filter-not-trait</c>), so an untagged process test runs on every edit
  ///     and a wrongly tagged pure test silently stops running there at all.</para></summary>
  [Fact]
  public void ProcessTier_EveryTestThatSpawnsCarriesTheTraitAndEveryTraitEarnsItsPlace()
  {
    string[] markers =
    [
        "Process.Start",
        "new Process(",
        "ProcessStartInfo",
        "Process.GetProcessById",
        "Process.GetProcesses",
        "System.Diagnostics.Process",
        "HostLaunchingRuntime",
        "DirectShellAccess",
        "Shell(\"",
        "TcpListener",
        "HttpListener",
        "LoopbackCallbackListener.Start",
        "NamedPipeServerStream",
        "NamedPipeClientStream",
        "AddEThangAgentCore",
        "AgentSessionFactory",
        "SessionOwningTest",
        "HostHarness",
        "ScriptedRootHost",
        "StubHostBuilder",
        "StubServerBuilder",
        "MockOpenRouterServer",
        "FakeBroker",
        "FakeConversationHost",
        "NonReadingPeer",
        "LspPipeClient",
        "DaemonHarness",
        "Avalonia.Headless",
        "using eThangAgent.ChildHost;",
        "AttachAsync",
        // The local HTTP surface: starting it opens a Kestrel listener, and its composition
        // builds the same composed container a session needs.
        "ApiServer.StartAsync",
        "ApiComposition.CreateAsync",
    ];

    // A test attribute, whatever the runner that supplies it: xUnit's Fact/Theory and the
    // Avalonia headless variants, which are the ones whose tests drive a real UI thread.
    string[] testAttributes = ["[Fact", "[Theory", "[AvaloniaFact", "[AvaloniaTheory"];

    string[] allowlist =
    [
        // This file names every marker as data, so it matches its own list by construction.
        "tests/eThangAgent.Agent.Application.Tests/DoctrineTests.cs",
        // The engine's semantics are pure; only the four Shell tests in it spawn, and they
        // carry the trait on the METHOD - the one shape the file-level check cannot see.
        "tests/eThangAgent.Roslyn.ACL.Tests/CSharpScriptExecEngineTests.cs",
    ];

    List<string> missingTrait = [];
    List<string> unearnedTrait = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      string text = File.ReadAllText(file);
      if (!testAttributes.Any(attribute => text.Contains(attribute, StringComparison.Ordinal)))
      {
        continue;
      }

      bool spawns = markers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
      bool carries = ProcessTraitPattern().IsMatch(text);
      if (spawns && !carries)
      {
        missingTrait.Add(relative);
      }
      else if (!spawns && carries)
      {
        unearnedTrait.Add(relative);
      }
    }

    Assert.True(missingTrait.Count == 0,
        "tests that spawn a process, open a listener, or build a composed container without "
        + "[Trait(\"Category\", \"Process\")] (the fast tier runs everything else, so these would "
        + "run on every edit): " + string.Join(", ", missingTrait));
    Assert.True(unearnedTrait.Count == 0,
        "tests carrying [Trait(\"Category\", \"Process\")] that spawn nothing (the fast tier is a "
        + "negative filter, so an unearned trait silently stops the test running there): "
        + string.Join(", ", unearnedTrait));
  }

  /// <summary>Issue #366: every test assembly takes its ceiling from Tests.Shared. A project that
  ///     does not reference it can only express a bound by writing its own, which is the shape the
  ///     ceiling rule exists to prevent.</summary>
  [Fact]
  public void TestCeilings_HaveOneSourceOfTruth()
  {
    List<string> violations = [];
    foreach (string project in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests"), "*.csproj",
        SearchOption.AllDirectories))
    {
      string relative = Path.GetRelativePath(RepoRoot(), project).Replace('\\', '/');
      if (relative.EndsWith("eThangAgent.Tests.Shared/eThangAgent.Tests.Shared.csproj", StringComparison.Ordinal)
          || relative.EndsWith("eThangAgent.TestSupport/eThangAgent.TestSupport.csproj", StringComparison.Ordinal)
          // The analyzer's own suite holds no waits to bound: its literal durations are the
          // analyzer's INPUT DATA, and it asserts on diagnostics rather than on time.
          || relative.EndsWith("eThangAgent.Analyzers.Tests/eThangAgent.Analyzers.Tests.csproj", StringComparison.Ordinal)
          || relative.Contains("/Stub", StringComparison.Ordinal))
      {
        continue;
      }

      if (!File.ReadAllText(project).Contains("eThangAgent.TestSupport.csproj", StringComparison.Ordinal))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "test projects without a Tests.Shared reference (the ceiling has one source of truth): "
        + string.Join(", ", violations));
  }

  /// <summary>Issue #372: process-global state is serialized by RULE, not by convention. A test
  ///     that sets <c>ETHANG_AGENT_DB</c> or moves the process working directory mutates state
  ///     every other test in the run shares, so it must join a serialized collection - the
  ///     collection is what makes the write safe, so the write and the membership are checked
  ///     together.
  ///     <para>Nothing enforced this before, and three classes had escaped: a race here fails a
  ///     test in a file its author never touched, which is the least debuggable failure the
  ///     suite can produce.</para></summary>
  [Fact]
  public void ProcessGlobalState_IsSerializedByRuleNotConvention()
  {
    string[] testAttributes = ["[Fact", "[Theory", "[AvaloniaFact", "[AvaloniaTheory"];

    // This file names every marker as data, so it matches its own list by construction.
    string[] allowlist = ["tests/eThangAgent.Agent.Application.Tests/DoctrineTests.cs"];

    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      string text = File.ReadAllText(file);
      if (!testAttributes.Any(attribute => text.Contains(attribute, StringComparison.Ordinal)))
      {
        continue;
      }

      if (CollectionAttributePattern().IsMatch(text))
      {
        continue;
      }

      if (DatabaseGlobalWritePattern().IsMatch(text)
          || WorkingDirectoryWritePattern().IsMatch(text)
          || SessionOwningDerivationPattern().IsMatch(text))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "tests touching process-global state outside a serialized collection (join a "
        + "[Collection] whose definition says it runs serially, or stop touching the global): "
        + string.Join(", ", violations));
  }

  /// <summary>A data: URL - an image's bytes leaving this process - is built in EXACTLY ONE place,
  ///     and that place consults <c>ImageResendPlan</c>. The rule is about the shape of the decision,
  ///     not about tidiness: the wire encoder, the context list and the transcript render all have
  ///     to agree about which pictures the model sees, and they agree because there is one condition
  ///     to consult rather than three to keep in step. A second place that spells <c>data:</c> is a
  ///     second answer waiting to disagree, and the disagreement costs megabytes on every later
  ///     request rather than failing anything.
  ///     <para>The check is over SOURCE text because the question is whether a second spelling exists
  ///     at all, which no runtime assertion can answer. The allowlist is one file: the builder every
  ///     provider encodes through, whose callers consult the plan before reaching it.</para></summary>
  [Fact]
  public void ImageBytes_LeaveThroughExactlyOneDataUrl()
  {
    string[] allowed = ["src/eThangAgent.Provider.Wire/ImageDataUrl.cs"];

    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowed.Contains(relative))
      {
        continue;
      }

      // Comment lines are excluded: a doc comment that DESCRIBES the URL shape builds nothing,
      // and the parser that reads one back is not a second place that emits one.
      if (File.ReadAllLines(file).Any(line => !IsComment(line) && DataUrlPattern().IsMatch(line)))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "a second data: URL spelling (image bytes leave through the encoder's one arm, which "
        + "consults ImageResendPlan): " + string.Join(", ", violations));
  }

  private static bool IsComment(string line)
  {
    string trimmed = line.TrimStart();
    return trimmed.StartsWith("//", StringComparison.Ordinal)
        || trimmed.StartsWith('*', StringComparison.Ordinal)
        || trimmed.StartsWith("/*", StringComparison.Ordinal);
  }

  /// <summary>A session image has exactly ONE store. Two implementations of "save an image for a
  ///     session" is the state this rule exists to prevent: a screenshot and a generated artifact
  ///     landing under different roots, named by different rules, read back by different code. The
  ///     check is over SOURCE text because the question is whether a second implementation exists
  ///     at all, which no runtime assertion can answer.
  ///     <para>The directory is deliberately not checked here: a rule for "where an image lives"
  ///     would have to name the folder in two places, which is the drift this rule forbids.</para>
  ///     </summary>
  [Fact]
  public void SessionImages_HaveExactlyOneStore()
  {
    string[] allowed = ["src/eThangAgent.FileSystem.ACL/SessionImageStore.cs"];

    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowed.Contains(relative))
      {
        continue;
      }

      // The pattern matches the interface appearing in a base list, not the name in prose.
      string text = File.ReadAllText(file);
      if (ImageStoreImplementationPattern().IsMatch(text))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "a second implementation of a session image store (implement IImageStore once, in "
        + "src/eThangAgent.FileSystem.ACL/SessionImageStore.cs): " + string.Join(", ", violations));
  }

  /// <summary>Whether a control's detach path reaches a DispatcherTimer.Stop call: the body of
  ///     its OnDetachedFromVisualTree override, or the body of one method that override calls
  ///     (release-the-subscriptions helpers are the ordinary shape). One level is deliberate -
  ///     the check exists to catch a timer nobody stops, not to build a call graph.</summary>
  private static bool DetachStopsItsTimer(string text)
  {
    int start = text.IndexOf("OnDetachedFromVisualTree(", StringComparison.Ordinal);
    if (start < 0)
    {
      return false;
    }

    int relative = text.AsSpan(start).IndexOf('{');
    if (relative < 0)
    {
      return false;
    }

    int open = start + relative;

    int depth = 0;
    int end = -1;
    for (int i = open; i < text.Length; i++)
    {
      if (text[i] == '{')
      {
        depth++;
      }
      else if (text[i] == '}' && --depth == 0)
      {
        end = i;
        break;
      }
    }

    if (end < 0)
    {
      return false;
    }

    string body = text[open..end];
    if (body.Contains(".Stop(", StringComparison.Ordinal))
    {
      return true;
    }

    foreach (Match call in MethodCallPattern().Matches(body))
    {
      int declaration = text.IndexOf(" void " + call.Groups[1].Value + "(", StringComparison.Ordinal);
      if (declaration >= 0
          && text[declaration..Math.Min(text.Length, declaration + 2000)].Contains(".Stop(", StringComparison.Ordinal))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>R5.4: a dispatcher timer is stopped by the same control that started it, when
  ///     that control leaves the visual tree. The dispatcher roots an armed timer and the
  ///     timer's tick delegate targets its owner, so a stopped-on-nothing timer keeps its owner
  ///     and everything the owner holds reachable for the life of the process.</summary>
  [Fact]
  public void DispatcherTimers_AreStopped_WhenTheirOwnerLeavesTheVisualTree()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string text = File.ReadAllText(file);
      if (!DispatcherTimerCreationPattern().IsMatch(text) || DetachStopsItsTimer(text))
      {
        continue;
      }

      violations.Add(Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/'));
    }

    Assert.True(violations.Count == 0,
        "a control that starts a DispatcherTimer must also stop it on detach "
        + "(override OnDetachedFromVisualTree and call Stop): " + string.Join(", ", violations));
  }

  /// <summary>No test may open the app's REAL database. <c>new AppDatabase()</c> with no path
  ///     resolves to the user's live file, and the constructor MIGRATES what it opens - so a test
  ///     that forgot its path would rewrite the schema of the database the person is working in,
  ///     and a migration that drops a table would destroy their work.
  ///     <para>THE INVARIANT IS MECHANICAL, NOT REMEMBERED. It used to hold because every test
  ///     file independently called <c>TemplateDatabase.Copy()</c>; a convention each new file has
  ///     to re-earn is one that eventually is not.</para>
  ///     <para>TWO SHAPES ARE REFUSED, and both are provably unsafe without knowing a variable's
  ///     provenance. A PATHLESS construction has no argument that makes it safe, because the
  ///     environment override is process-wide and another test can clear it. A construction from
  ///     a STRING LITERAL names a fixed location, and no fixed location is a run-root path - the
  ///     root is named for the process and carries a fresh GUID each run.</para>
  ///     <para>A construction from a VARIABLE is allowed: the helpers that own one
  ///     (<c>TemplateDatabase</c>, the two <c>TestAppDatabase</c> types) build it from the run
  ///     root, and a check that tried to follow every variable would be guessing rather than
  ///     checking.</para></summary>
  [Fact]
  public void Tests_NeverOpenTheLiveAppDatabase()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      // Comments are stripped first: a doc comment that NAMES the unsafe shape is describing the
      // rule, not breaking it.
      string code = string.Join('\n', File.ReadAllLines(file)
          .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
      foreach (Match match in AppDatabaseConstructionPattern().Matches(code))
      {
        string arguments = match.Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(arguments))
        {
          violations.Add(relative + " constructs AppDatabase with no path");
        }
        else if (arguments.StartsWith('"', StringComparison.Ordinal))
        {
          violations.Add(relative + " constructs AppDatabase from the literal " + arguments);
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a test opening the app's real database (the constructor migrates it, so this rewrites "
        + "the user's schema; use TemplateDatabase.Copy or a TestTempRoot path): "
        + string.Join("; ", violations));
  }

  /// <summary>A Windows workflow step that reads an environment variable as a bare shell
  ///     variable must declare bash: the default shell on a Windows runner is PowerShell, where
  ///     an environment variable is <c>$env:NAME</c> and <c>$NAME</c> is an unset variable that
  ///     expands to nothing. A release step that passed <c>--version "$VERSION"</c> to the pack
  ///     tool under PowerShell handed it an empty version and failed the release.</summary>
  [Fact]
  public void WindowsWorkflowSteps_ReadingAnEnvironmentVariableAsAShellVariable_DeclareBash()
  {
    List<string> violations = [];
    string directory = Path.Combine(RepoRoot(), ".github", "workflows");
    foreach (string file in Directory.EnumerateFiles(directory, "*.yml").OrderBy(f => f, StringComparer.Ordinal))
    {
      string workflow = Path.GetFileName(file);
      YamlMappingNode root = LoadWorkflow(file);
      List<string> workflowEnvironment = [.. MappingKeys(root, "env")];
      foreach ((string jobName, YamlMappingNode job) in MappingEntries(root, "jobs"))
      {
        violations.AddRange(JobViolations(workflow, jobName, job, workflowEnvironment));
      }
    }

    Assert.True(violations.Count == 0,
        "a Windows workflow step reads an environment variable as a shell variable, which PowerShell "
        + "expands to nothing (declare shell: bash or read $env:NAME): " + string.Join("; ", violations));
  }

  /// <summary>A job whose needs lists a job that cannot run under the same trigger is skipped:
  ///     GitHub Actions skips a job when any job in its needs was skipped, so a master-only job
  ///     that needs a pull-request-only job never runs. The release tag job was skipped on every
  ///     push to master after the pull-request-only release-label gate joined its needs.</summary>
  [Fact]
  public void WorkflowJobs_NeverNeedAJobThatCannotRunUnderTheSameTrigger()
  {
    List<string> violations = [];
    string directory = Path.Combine(RepoRoot(), ".github", "workflows");
    foreach (string file in Directory.EnumerateFiles(directory, "*.yml").OrderBy(f => f, StringComparer.Ordinal))
    {
      string workflow = Path.GetFileName(file);
      YamlMappingNode root = LoadWorkflow(file);
      List<string> triggers = WorkflowEvents(root);
      List<(string Name, YamlMappingNode Node)> jobs = [.. MappingEntries(root, "jobs")];
      Dictionary<string, HashSet<string>> allowed = jobs.ToDictionary(
          job => job.Name,
          job => EventsAllowedBy(triggers, Scalar(job.Node, "if")),
          StringComparer.Ordinal);
      foreach ((string jobName, YamlMappingNode job) in jobs)
      {
        foreach (string needed in NeededJobs(job))
        {
          if (!allowed.TryGetValue(needed, out HashSet<string>? neededEvents))
          {
            violations.Add(workflow + " job '" + jobName + "' needs unknown job '" + needed + "'");
            continue;
          }

          foreach (string trigger in allowed[jobName].Where(trigger => !neededEvents.Contains(trigger)))
          {
            violations.Add(workflow + " job '" + jobName + "' runs on '" + trigger + "' but needs '" + needed
                + "', which cannot run on '" + trigger + "'");
          }
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a workflow job needs a job that cannot run under the same trigger, so GitHub Actions skips it "
        + "(a skipped need skips the dependent job): " + string.Join("; ", violations));
  }

  /// <summary>Stryker refuses to start when its high threshold is below its low one, and the
  ///     mutation job passes a project's baseline as the low threshold: a high threshold fixed at
  ///     80 failed the Capability job the moment the ratchet lifted its baseline to 96, before a
  ///     single mutant ran. The high threshold follows the baseline, and every project the matrix
  ///     mutates carries a baseline that is a percentage.</summary>
  [Fact]
  public void MutationWorkflow_ThresholdsNeverContradictABaseline()
  {
    YamlMappingNode root = LoadWorkflow(Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml"));
    YamlMappingNode job = MappingEntries(root, "jobs").Single(entry => entry.Name == "mutation").Node;
    Dictionary<string, int> baselines = MutationBaselines();
    List<string> violations = [
      .. BaselineViolations(baselines),
      .. ThresholdViolations(job, baselines),
      .. MatrixSourceViolations(root, job),
    ];
    Assert.True(violations.Count == 0,
        "the mutation job's thresholds contradict mutation-baseline.json, so Stryker refuses to run: "
        + string.Join("; ", violations));
  }

  /// <summary>The mutation job leaves the process tier out: the tier spawns the real child host
  ///     and language-server daemon, which the mutation job does not build, and a mutant that
  ///     breaks a spawn would wait out the test ceiling once per test. The exclusion is the
  ///     suite's own category switch, so it reaches every project the matrix discovers.</summary>
  [Fact]
  public void MutationWorkflow_ExcludesTheProcessTier()
  {
    YamlMappingNode root = LoadWorkflow(Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml"));
    YamlMappingNode job = MappingEntries(root, "jobs").Single(entry => entry.Name == "mutation").Node;
    YamlMappingNode step = SequenceMappings(job, "steps")
        .Single(candidate => Scalar(candidate, "name") == "Run Stryker");
    string? excluded = Child(step, "env") is YamlMappingNode env
        ? Scalar(env, ExcludedTestCategories.Variable)
        : null;
    Assert.True(excluded == CeilingTestFramework.ProcessTrait,
        "the Run Stryker step does not set " + ExcludedTestCategories.Variable + " to "
        + CeilingTestFramework.ProcessTrait + ", so the process tier runs under mutation: "
        + (excluded ?? "(unset)"));
  }

  /// <summary>The mutation job mutates only the code a change touched: Stryker's --since filter
  ///     scopes the run to the files changed since the base commit, and the gate compares that
  ///     score with the project's baseline. The base commit is the plan job's output, so the
  ///     matrix and the mutation scope cannot disagree about what changed, and the plan narrows
  ///     on every event rather than only on pull requests.</summary>
  [Fact]
  public void MutationWorkflow_MutatesOnlyChangedCode()
  {
    YamlMappingNode root = LoadWorkflow(Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml"));
    YamlMappingNode job = MappingEntries(root, "jobs").Single(entry => entry.Name == "mutation").Node;
    YamlMappingNode plan = MappingEntries(root, "jobs").Single(entry => entry.Name == "mutation-plan").Node;
    YamlMappingNode step = SequenceMappings(job, "steps")
        .Single(candidate => Scalar(candidate, "name") == "Run Stryker");
    List<string> violations = [];
    if (!StepRun(job, "Run Stryker").Contains("--since:", StringComparison.Ordinal))
    {
      violations.Add("the Run Stryker step passes no --since filter");
    }

    string? since = Child(step, "env") is YamlMappingNode env ? Scalar(env, "STRYKER_SINCE") : null;
    if (since != "${{ needs.mutation-plan.outputs.since }}")
    {
      violations.Add("the Run Stryker step does not take its base commit from the plan job's since output");
    }

    if (Child(plan, "outputs") is not YamlMappingNode outputs
        || Scalar(outputs, "since") != "${{ steps.base.outputs.since }}")
    {
      violations.Add("the mutation-plan job exposes no since output from its base step");
    }

    if (!StepRun(plan, "Plan the mutation matrix").Contains("--changed-files", StringComparison.Ordinal))
    {
      violations.Add("the Plan the mutation matrix step does not pass --changed-files");
    }

    Assert.True(violations.Count == 0,
        "the mutation job does not scope its run to the code the change touched: "
        + string.Join("; ", violations));
  }

  /// <summary>The winget submission runs wingetcreate, which ships as a standalone executable
  ///     from aka.ms/wingetcreate/latest and is not a NuGet package: a
  ///     <c>dotnet tool install --global wingetcreate</c> fails before the tool runs. The token
  ///     travels in WINGET_CREATE_GITHUB_TOKEN rather than on the command line, where
  ///     wingetcreate warns it may be logged, and --no-open keeps a headless runner from
  ///     trying to launch a browser.</summary>
  [Fact]
  public void ReleaseWorkflow_WingetSubmission_UsesTheStandaloneExeAndAnEnvironmentToken()
  {
    YamlMappingNode root = LoadWorkflow(Path.Combine(RepoRoot(), ".github", "workflows", "release.yml"));
    YamlMappingNode job = MappingEntries(root, "jobs").Single(entry => entry.Name == "release").Node;
    YamlMappingNode step = SequenceMappings(job, "steps")
        .Single(candidate => Scalar(candidate, "name") == "Submit winget update");
    string run = Scalar(step, "run") ?? string.Empty;
    string? token = Child(step, "env") is YamlMappingNode env
        ? Scalar(env, "WINGET_CREATE_GITHUB_TOKEN")
        : null;
    List<string> violations = [];
    if (!run.Contains("https://aka.ms/wingetcreate/latest", StringComparison.Ordinal))
    {
      violations.Add("the step does not fetch wingetcreate from https://aka.ms/wingetcreate/latest");
    }

    if (run.Contains("dotnet tool install", StringComparison.Ordinal))
    {
      violations.Add("the step installs wingetcreate as a .NET tool, which does not exist on NuGet");
    }

    if (run.Contains("--token", StringComparison.Ordinal))
    {
      violations.Add("the step passes --token on the command line");
    }

    if (!run.Contains("--submit", StringComparison.Ordinal) || !run.Contains("--no-open", StringComparison.Ordinal))
    {
      violations.Add("the step does not submit with --submit --no-open");
    }

    if (token != "${{ secrets.WINGET_TOKEN }}")
    {
      violations.Add("WINGET_CREATE_GITHUB_TOKEN is " + (token ?? "(unset)") + " rather than ${{ secrets.WINGET_TOKEN }}");
    }

    Assert.True(violations.Count == 0,
        "the winget submission step cannot submit a release update: " + string.Join("; ", violations));
  }

  private static IEnumerable<string> BaselineViolations(Dictionary<string, int> baselines)
  {
    foreach ((string project, int minimum) in baselines.OrderBy(entry => entry.Key, StringComparer.Ordinal))
    {
      if (minimum is < 0 or > 100)
      {
        yield return $"mutation-baseline.json holds {project} at {minimum}, not a percentage";
      }
    }
  }

  private static IEnumerable<string> MatrixSourceViolations(YamlMappingNode root, YamlMappingNode job)
  {
    if (!NeededJobs(job).Contains("mutation-plan", StringComparer.Ordinal))
    {
      yield return "the mutation job does not need the mutation-plan job";
    }

    string matrix = Child(job, "strategy") is YamlMappingNode strategy ? Scalar(strategy, "matrix") ?? string.Empty : string.Empty;
    if (!matrix.Contains("fromJSON(needs.mutation-plan.outputs.matrix)", StringComparison.Ordinal))
    {
      yield return "the mutation job's matrix is not taken from the mutation-plan job's matrix output";
    }

    YamlMappingNode? plan = MappingEntries(root, "jobs")
        .Where(entry => entry.Name == "mutation-plan")
        .Select(entry => (YamlMappingNode?)entry.Node)
        .FirstOrDefault();
    if (plan is null)
    {
      yield return "the mutation-plan job is missing";
      yield break;
    }

    if (!StepRun(plan, "Plan the mutation matrix").Contains("--plan", StringComparison.Ordinal))
    {
      yield return "the Plan the mutation matrix step does not run the mutation gate's --plan mode";
    }
  }

  private static IEnumerable<string> ThresholdViolations(YamlMappingNode job, Dictionary<string, int> baselines)
  {
    Match high = ThresholdHighPattern().Match(StepRun(job, "Run Stryker"));
    if (!high.Success)
    {
      yield return "the Run Stryker step passes no --threshold-high";
      yield break;
    }

    string value = high.Groups["value"].Value.Trim().Trim('\'');
    int highest = baselines.Count == 0 ? 0 : baselines.Values.Max();
    if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int literal))
    {
      if (literal < highest)
      {
        yield return $"the Run Stryker step fixes --threshold-high at {literal}, below the highest baseline {highest}";
      }

      yield break;
    }

    if (value != "$env:STRYKER_HIGH" || !DerivedThresholdHighPattern().IsMatch(StepRun(job, "Resolve mutation scope")))
    {
      yield return "the Resolve mutation scope step does not derive STRYKER_HIGH from the project's baseline";
    }
  }

  /// <summary>The workflow's trigger names: the `on` key as a scalar, a sequence, or a mapping's keys.</summary>
  private static List<string> WorkflowEvents(YamlMappingNode root)
  {
    YamlNode? on = root.Children
        .FirstOrDefault(entry => entry.Key is YamlScalarNode key && key.Value is "on" or "true").Value;
    return on switch
    {
      YamlScalarNode scalar when scalar.Value is { Length: > 0 } name => [name],
      YamlSequenceNode sequence => [.. sequence.Children.OfType<YamlScalarNode>().Select(node => node.Value ?? string.Empty)],
      YamlMappingNode mapping => [.. mapping.Children.Keys.OfType<YamlScalarNode>().Select(node => node.Value ?? string.Empty)],
      _ => [],
    };
  }

  /// <summary>The triggers a job's `if` allows: an event_name equality narrows to that event, an
  ///     event_name inequality removes that event, and no event_name predicate allows every
  ///     trigger. A job that needs a job allowed fewer triggers is skipped on the difference.</summary>
  private static HashSet<string> EventsAllowedBy(List<string> triggers, string? condition)
  {
    HashSet<string> allowed = [.. triggers];
    if (string.IsNullOrWhiteSpace(condition))
    {
      return allowed;
    }

    MatchCollection equalities = EventNameEquality().Matches(condition);
    if (equalities.Count > 0)
    {
      HashSet<string> named = [.. equalities.Select(match => match.Groups[1].Value)];
      allowed.IntersectWith(named);
    }

    foreach (Match inequality in EventNameInequality().Matches(condition))
    {
      _ = allowed.Remove(inequality.Groups[1].Value);
    }

    return allowed;
  }

  /// <summary>The jobs a job's `needs` names: a scalar, or a sequence of scalars.</summary>
  private static List<string> NeededJobs(YamlMappingNode job) => Child(job, "needs") switch
  {
    YamlScalarNode scalar when scalar.Value is { Length: > 0 } name => [name],
    YamlSequenceNode sequence => [.. sequence.Children.OfType<YamlScalarNode>().Select(node => node.Value ?? string.Empty)],
    _ => [],
  };

  private static List<string> JobViolations(string workflow, string jobName, YamlMappingNode job,
      List<string> workflowEnvironment)
  {
    List<string> violations = [];
    string runner = Scalar(job, "runs-on") ?? string.Empty;
    if (!runner.Contains("windows", StringComparison.OrdinalIgnoreCase))
    {
      return violations;
    }

    List<string> jobEnvironment = [.. workflowEnvironment, .. MappingKeys(job, "env")];
    foreach (YamlMappingNode step in SequenceMappings(job, "steps"))
    {
      violations.AddRange(StepViolations(workflow, jobName, step, jobEnvironment));
    }

    return violations;
  }

  private static List<string> StepViolations(string workflow, string jobName, YamlMappingNode step,
      List<string> jobEnvironment)
  {
    List<string> violations = [];
    if (Scalar(step, "shell") is "bash" or "sh")
    {
      return violations;
    }

    string run = Scalar(step, "run") ?? string.Empty;
    string stepName = Scalar(step, "name") ?? "unnamed";
    foreach (string variable in jobEnvironment.Concat(MappingKeys(step, "env")))
    {
      string pattern = @"\$(?:\{" + Regex.Escape(variable) + @"\}|" + Regex.Escape(variable) + @"\b)";
      if (Regex.IsMatch(run, pattern, RegexOptions.CultureInvariant))
      {
        violations.Add(workflow + " job '" + jobName + "' step '" + stepName
            + "' reads $" + variable + " without shell: bash");
      }
    }

    return violations;
  }

  private static Dictionary<string, int> MutationBaselines()
  {
    using JsonDocument document = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(RepoRoot(), "mutation-baseline.json")));
    return document.RootElement.GetProperty("projects").EnumerateObject()
        .ToDictionary(entry => entry.Name, entry => entry.Value.GetInt32(), StringComparer.Ordinal);
  }

  private static string StepRun(YamlMappingNode job, string stepName)
      => SequenceMappings(job, "steps")
          .Where(step => Scalar(step, "name") == stepName)
          .Select(step => Scalar(step, "run"))
          .OfType<string>()
          .SingleOrDefault() ?? string.Empty;
  private static YamlMappingNode LoadWorkflow(string file)
  {
    YamlStream stream = [];
    using StringReader reader = new(File.ReadAllText(file));
    stream.Load(reader);
    return (YamlMappingNode)stream.Documents[0].RootNode;
  }

  private static YamlNode? Child(YamlMappingNode parent, string key)
      => parent.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? value) ? value : null;

  private static string? Scalar(YamlMappingNode parent, string key)
      => Child(parent, key) is YamlScalarNode scalar ? scalar.Value : null;

  private static IEnumerable<string> MappingKeys(YamlMappingNode parent, string key)
      => Child(parent, key) is YamlMappingNode mapping
          ? mapping.Children.Keys.Select(node => ((YamlScalarNode)node).Value ?? string.Empty)
          : [];

  private static IEnumerable<(string Name, YamlMappingNode Node)> MappingEntries(YamlMappingNode parent, string key)
      => Child(parent, key) is YamlMappingNode mapping
          ? mapping.Children
              .Where(entry => entry.Value is YamlMappingNode)
              .Select(entry => (((YamlScalarNode)entry.Key).Value ?? string.Empty, (YamlMappingNode)entry.Value))
          : [];

  private static IEnumerable<YamlMappingNode> SequenceMappings(YamlMappingNode parent, string key)
      => Child(parent, key) is YamlSequenceNode sequence
          ? sequence.Children.OfType<YamlMappingNode>()
          : [];
}
