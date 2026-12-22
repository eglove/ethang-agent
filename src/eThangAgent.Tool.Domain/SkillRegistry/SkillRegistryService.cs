// Named decisions: skill-directory files are small and local; sync file IO
// inside the async service keeps the pipeline simple without meaningful
// blocking (the DirectorySkillSource precedent). Staging cleanup is
// best-effort by spec (a stale temp dir is never worth failing a tool).
#pragma warning disable CA1849 // Call async methods when in an async method
#pragma warning disable CA1031 // Do not catch general exception types
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.ToolDomain.Mcp;

namespace eThangAgent.ToolDomain;

/// <summary>The outcome of one install or update (plan #29 task 6): the skills promoted, the
///     MCP servers added, and - because a repository is unpacked into whatever it carries -
///     the artifacts that could not be installed and the notes worth telling the user.</summary>
public sealed record SkillInstallReport(
    IReadOnlyList<string> InstalledNames,
    string TargetDirectory,
    IReadOnlyList<ScanFinding> AdvisoryFindings,
    bool AdvisoryConfirmed,
    IReadOnlyList<string> InstalledServers,
    IReadOnlyList<string> Failures,
    IReadOnlyList<string> Notes);

/// <summary>Orchestrates the skill registry pipeline (spec #27): resolve the
/// address (skills.sh entries through the JSON API), shallow-clone into OS
/// temp staging, normalize both layouts, scan every staged file (BLOCK
/// aborts unconditionally; advisory findings gate the install behind
/// confirmFindings), refuse name collisions against the catalog (built-ins
/// authoritative), then promote
/// into the resolved target directory. The running hot-reload watcher
/// announces the change with no wiring here.</summary>
/// <summary>Where the registry writes its provenance records and which workspace they belong
///     to. Grouped so the service's constructor stays within the parameter budget the rest of
///     the harness holds to.</summary>
public sealed record SkillRegistryProvenance(ISkillInstallationStore Store, string WorkspaceId);

public sealed class SkillRegistryService(
    ISkillRegistryAccess registry,
    ISkillsShAccess skillsSh,
    ISkillCatalog catalog,
    Func<string?> defaultTargetResolver,
    Func<IReadOnlyList<SkillDirectory>> configuredDirectoriesResolver,
    IMcpServerAccess mcpAccess,
    SkillRegistryProvenance provenance)
{
  private const long MaxScanFileBytes = 1024 * 1024;

  private readonly string? _workspaceId = string.IsNullOrWhiteSpace(provenance.WorkspaceId) ? null : provenance.WorkspaceId;

  /// <summary>What the skill half of one install produced: the directory promoted into (empty
  ///     when the repository carried no skill) and the advisory findings it was confirmed past.</summary>
  private sealed record SkillInstallOutcome(string TargetDirectory, IReadOnlyList<ScanFinding> AdvisoryFindings);

  public async Task<Result<SkillInstallReport>> InstallAsync(
      SkillAddress address, string? explicitTarget, bool force, bool confirmFindings, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(address);
    Result<SkillAddress> resolved = await ResolveAsync(address, ct).ConfigureAwait(false);
    return resolved.IsSuccess
        ? await CloneAndInstallAsync(resolved.Value, explicitTarget, force, confirmFindings, ct).ConfigureAwait(false)
        : Result.Failure<SkillInstallReport>(resolved.Error);
  }

  /// <summary>Update = the install pipeline with force implied and advisory
  /// findings pre-confirmed (the user approved this skill once — that is
  /// what update means). The named skill must already exist in the target;
  /// the address is given fresh every time (no stored provenance, spec
  /// decision 8).</summary>
  public Task<Result<SkillInstallReport>> UpdateAsync(
      string skillName, SkillAddress address, string? explicitTarget, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(address);
    string targetDir = ResolveTargetDirOrNull(explicitTarget);
    return targetDir.Length == 0
        ? Task.FromResult(ToReport(NoTarget()))
        : UpdateCoreAsync(skillName, address, explicitTarget, targetDir, ct);
  }

  private Task<Result<SkillInstallReport>> UpdateCoreAsync(
      string skillName, SkillAddress address, string? explicitTarget, string targetDir, CancellationToken ct) =>
      Directory.Exists(Path.Combine(targetDir, skillName))
          ? InstallAsync(address, explicitTarget, force: true, confirmFindings: true, ct)
          : Task.FromResult(ToReport(Result.Failure<string>(new DomainError("NotInstalled",
              $"Skill '{skillName}' is not installed in the resolved target; use install first."))));

  private static Result<SkillInstallReport> ToReport(Result<string> failure)
  {
    DomainError error = failure.Error ?? new DomainError("Unknown", "target resolution failed");
    return Result.Failure<SkillInstallReport>(error);
  }

  /// <summary>Removes one installed skill folder. With an explicit target the
  /// path is exact; without one both configured directories are searched:
  /// exactly one hit removes it, two hits are ambiguous, zero is not found.</summary>
  public async Task<Result<string>> UninstallAsync(string skillName, string? explicitTarget, CancellationToken ct = default)
  {
    Result<string> removed = explicitTarget is not null
        ? await RemoveFromScopeAsync(skillName, explicitTarget, ct).ConfigureAwait(false)
        : await RemoveFromAnyScopeAsync(skillName, ct).ConfigureAwait(false);
    if (removed.IsSuccess)
    {
      await ForgetAsync(skillName, explicitTarget, ct).ConfigureAwait(false);
    }

    return removed;
  }

  private async Task<Result<string>> RemoveFromScopeAsync(string skillName, string scope, CancellationToken ct)
  {
    string dir = ResolveTargetDirOrNull(scope);
    return dir.Length == 0
        ? NoTarget()
        : await RemoveExactAsync(Path.Combine(dir, skillName), ct).ConfigureAwait(false);
  }

  private async Task<Result<string>> RemoveFromAnyScopeAsync(string skillName, CancellationToken ct)
  {
    IReadOnlyList<SkillDirectory> dirs = configuredDirectoriesResolver();
    List<string> hits = [.. dirs.Select(d => Path.Combine(d.Path, skillName)).Where(Directory.Exists)];
    return hits.Count switch
    {
      0 => Result.Failure<string>(new DomainError("SkillNotFound",
          $"No installed skill named '{skillName}' was found in any configured directory.")),
      1 => await RemoveExactAsync(hits[0], ct).ConfigureAwait(false),
      _ => Result.Failure<string>(new DomainError("AmbiguousUninstall",
          $"'{skillName}' exists in multiple configured directories: {string.Join("; ", hits)}. Name the target directory explicitly.")),
    };
  }

  /// <summary>Records what one install landed: every skill promoted and every MCP server
  ///     added, with the address it came from. Best effort by design - a record that could not
  ///     be written is provenance lost, never an install undone.</summary>
  private async Task RecordAsync(SkillAddress address, RepoArtifacts artifacts,
      IReadOnlyList<string> installedSkills, IReadOnlyList<string> installedServers,
      string targetDirectory, string scope, CancellationToken ct)
  {
    DateTimeOffset now = DateTimeOffset.UtcNow;
    foreach (string name in installedSkills)
    {
      _ = await provenance.Store.RecordAsync(new SkillInstallation("skill", name, scope, ScopeWorkspaceId(scope),
          Path.Combine(targetDirectory, name), address.Raw, "model", now), ct).ConfigureAwait(false);
    }

    foreach (string name in installedServers)
    {
      _ = await provenance.Store.RecordAsync(new SkillInstallation("mcp", name, scope, ScopeWorkspaceId(scope),
          TargetPath: null, address.Raw, "model", now), ct).ConfigureAwait(false);
    }

    _ = artifacts;
  }

  /// <summary>Drops the provenance of one removed skill. A record that is not there is not an
  ///     error, and a store failure never fails the removal that already happened.</summary>
  private async Task ForgetAsync(string skillName, string? scope, CancellationToken ct)
  {
    string? owner = scope == "global" ? null : _workspaceId;
    _ = await provenance.Store.RemoveAsync("skill", skillName, owner, ct).ConfigureAwait(false);
  }

  private string? ScopeWorkspaceId(string scope) => scope == "workspace" ? _workspaceId : null;

  public async Task<Result<IReadOnlyList<SkillsShEntry>>> SearchAsync(string query, CancellationToken ct = default)
  {
    Result<string> json = await skillsSh.FetchSearchAsync(query, ct).ConfigureAwait(false);
    return json.IsSuccess
        ? SkillsShSearchParser.ParseSearch(json.Value)
        : Result.Failure<IReadOnlyList<SkillsShEntry>>(json.Error);
  }

  private async Task<Result<SkillInstallReport>> CloneAndInstallAsync(
      SkillAddress address, string? explicitTarget, bool force, bool confirmFindings, CancellationToken ct)
  {
    string staging = Path.Combine(Path.GetTempPath(), "ethang-skill-install-" + Guid.NewGuid().ToString("N"));
    Result<string> clone = await registry.CloneAsync(new CloneRequest(address.ToCloneUrl(), staging), ct).ConfigureAwait(false);
    if (!clone.IsSuccess)
    {
      return Result.Failure<SkillInstallReport>(clone.Error);
    }

    try
    {
      Result<RepoArtifacts> classified = RepoClassifier.Classify(clone.Value, address.SubSkill, address.Repo);
      if (!classified.IsSuccess)
      {
        return Result.Failure<SkillInstallReport>(classified.Error);
      }

      RepoArtifacts artifacts = classified.Value;
      string? scope = explicitTarget ?? defaultTargetResolver();
      Result<SkillInstallOutcome> installedSkills =
          await InstallSkillsAsync(artifacts, scope, force, confirmFindings, ct).ConfigureAwait(false);
      if (!installedSkills.IsSuccess)
      {
        return Result.Failure<SkillInstallReport>(installedSkills.Error);
      }

      (List<string> servers, List<string> failures) = await AddServersAsync(artifacts, scope ?? "global", ct).ConfigureAwait(false);
      List<string> installed = [.. artifacts.Skills.Select(s => s.Name)];
      await RecordAsync(address, artifacts, installed, servers, installedSkills.Value.TargetDirectory,
          scope ?? "global", ct).ConfigureAwait(false);
      return installed.Count == 0 && servers.Count == 0 && failures.Count > 0
          ? Result.Failure<SkillInstallReport>(new DomainError("InstallFailed",
              "Nothing was installed:\n" + string.Join("\n", failures)))
          : Result.Success(new SkillInstallReport(installed, installedSkills.Value.TargetDirectory,
              installedSkills.Value.AdvisoryFindings, AdvisoryConfirmed: installedSkills.Value.AdvisoryFindings.Count > 0,
              servers, failures, artifacts.Notes));
    }
    finally
    {
      await registry.DiscardStagingAsync(staging, CancellationToken.None).ConfigureAwait(false);
    }
  }

  /// <summary>The skill half of one install: resolve the target directory for the scope,
  ///     scan the staged folders, gate advisory findings behind confirmation, refuse name
  ///     collisions, and promote. A repository carrying no skill folder installs nothing
  ///     here and needs no configured directory.</summary>
  private async Task<Result<SkillInstallOutcome>> InstallSkillsAsync(
      RepoArtifacts artifacts, string? scope, bool force, bool confirmFindings, CancellationToken ct)
  {
    if (artifacts.Skills.Count == 0)
    {
      return Result.Success(new SkillInstallOutcome(string.Empty, []));
    }

    if (scope is null)
    {
      return Result.Failure<SkillInstallOutcome>(NoTargetError());
    }

    Result<string> target = ResolveDirectory(scope);
    if (!target.IsSuccess)
    {
      return Result.Failure<SkillInstallOutcome>(target.Error);
    }

    Result<IReadOnlyList<ScanFinding>> scan = ScanStaged(artifacts.Skills);
    if (!scan.IsSuccess)
    {
      return Result.Failure<SkillInstallOutcome>(scan.Error);
    }

    IReadOnlyList<ScanFinding> advisory = scan.Value;
    if (advisory.Count > 0 && !confirmFindings)
    {
      return Result.Failure<SkillInstallOutcome>(new DomainError("AdvisoryFindings",
          "Advisory findings require user confirmation before install:\n" + RenderFindings(advisory) +
          "\nRetry with confirm_findings=true after the user has seen and accepted them."));
    }

    Result<SkillInstallReport> gate = await CheckCollisionsAsync(artifacts.Skills, target.Value, force, ct).ConfigureAwait(false);
    if (!gate.IsSuccess)
    {
      return Result.Failure<SkillInstallOutcome>(gate.Error);
    }

    foreach (PromoteRequest request in artifacts.Skills.Select(s => new PromoteRequest(s.SourcePath, target.Value, force)))
    {
      Result<string> promoted = await registry.PromoteAsync(request, ct).ConfigureAwait(false);
      if (!promoted.IsSuccess)
      {
        return Result.Failure<SkillInstallOutcome>(promoted.Error);
      }
    }

    return Result.Success(new SkillInstallOutcome(target.Value, advisory));
  }

  /// <summary>The MCP half of one install: every server the repository declares is added
  ///     through the MCP seam at the same scope, which verifies the launch by connecting
  ///     before it stores the row. A server that cannot be launched is reported, not
  ///     dropped, and never aborts the skills beside it.</summary>
  private async Task<(List<string> Servers, List<string> Failures)> AddServersAsync(
      RepoArtifacts artifacts, string scope, CancellationToken ct)
  {
    List<string> servers = [];
    List<string> failures = [];
    foreach (RepoMcpServer server in artifacts.McpServers)
    {
      if (server.Problem is not null)
      {
        failures.Add($"{server.Name}: {server.Problem}");
        continue;
      }

      McpOutcome outcome = await mcpAccess.ExecuteAsync(
          new McpCommand.AddServer(ToSpec(server, scope)), ct).ConfigureAwait(false);
      switch (outcome)
      {
        case McpOutcome.Added added:
          servers.Add(added.Name);
          break;
        case McpOutcome.Failure failure:
          failures.Add($"{server.Name}: Error [{failure.Code}]: {failure.Message}");
          break;
        default:
          failures.Add($"{server.Name}: unexpected outcome {outcome.GetType().Name}");
          break;
      }
    }

    return (servers, failures);
  }

  private static McpServerSpec ToSpec(RepoMcpServer server, string scope) => new(
      server.Name,
      McpTransport.Stdio,
      server.Command,
      server.Args,
      server.Env,
      new Dictionary<string, string>(StringComparer.Ordinal),
      scope == "workspace" ? McpServerScope.Workspace : McpServerScope.Global,
      server.PinnedVersion,
      McpGateMode.None);


  private async Task<Result<SkillInstallReport>> CheckCollisionsAsync(
      IReadOnlyList<StagedSkill> staged, string targetDirectory, bool force, CancellationToken ct)
  {
    Result<IReadOnlyList<SkillDefinition>> catalogList = await catalog.ListAsync(ct).ConfigureAwait(false);
    if (!catalogList.IsSuccess)
    {
      return Result.Failure<SkillInstallReport>(catalogList.Error);
    }

    foreach ((StagedSkill stagedSkill, SkillDefinition? held) in
        staged.Select(skill => (stagedSkill: skill, held: catalogList.Value.FirstOrDefault(s => s.Name == skill.Name))))
    {
      if (held is null)
      {
        continue;
      }

      if (held.Source != SkillSource.File)
      {
        return Result.Failure<SkillInstallReport>(new DomainError("NameCollision",
            $"'{stagedSkill.Name}' collides with a {held.Source.ToString().ToUpperInvariant()} skill — built-ins are authoritative and a file skill is not installed content."));
      }
    }

    return staged.FirstOrDefault(skill => Directory.Exists(Path.Combine(targetDirectory, skill.Name))) is StagedSkill existing && !force
        ? Result.Failure<SkillInstallReport>(new DomainError("NameCollision",
            $"'{existing.Name}' already exists in the target directory; retry with force to replace it."))
        : Result.Success(new SkillInstallReport([], targetDirectory, [], AdvisoryConfirmed: false, [], [], []));

  }

  private static Result<IReadOnlyList<ScanFinding>> ScanStaged(IReadOnlyList<StagedSkill> staged)
  {
    List<ScanFinding> advisory = [];
    foreach (string file in staged.SelectMany(s => Directory.EnumerateFiles(s.SourcePath, "*", SearchOption.AllDirectories)))
    {
      string relative = Path.GetRelativePath(FindOwner(staged, file), file);
      FileInfo info = new(file);
      if (info.Length > MaxScanFileBytes)
      {
        advisory.Add(new ScanFinding(FindingSeverity.Advisory, "FileTooLarge", relative, 0));
        continue;
      }

      byte[] bytes = File.ReadAllBytes(file);
      if (SkillContentScanner.LooksBinary(Path.GetExtension(file), bytes.AsSpan(0, Math.Min(bytes.Length, 8 * 1024))))
      {
        advisory.Add(new ScanFinding(FindingSeverity.Advisory, "BinarySkipped", relative, 0));
        continue;
      }

      string text = File.ReadAllText(file);
      ScanResult result = SkillContentScanner.ScanFile(relative, text);
      if (result.HasBlock)
      {
        ScanFinding block = result.Findings.First(f => f.Severity == FindingSeverity.Block);
        return Result.Failure<IReadOnlyList<ScanFinding>>(new DomainError("BlockedContent",
            "Install aborted: BLOCK-level content finding. This content must never enter the model's context.\n" +
            RenderFindings([block]) + $"\n(File: {relative})"));
      }

      advisory.AddRange(result.Findings);
    }

    return Result.Success<IReadOnlyList<ScanFinding>>(advisory);
  }

  private static string FindOwner(IReadOnlyList<StagedSkill> staged, string file) =>
      staged.First(s => file.StartsWith(s.SourcePath, StringComparison.Ordinal)).SourcePath;

  private async Task<Result<SkillAddress>> ResolveAsync(SkillAddress address, CancellationToken ct)
  {
    if (address.Kind != SkillAddressKind.SkillsShEntry)
    {
      return Result.Success(address);
    }

    Result<IReadOnlyList<SkillsShEntry>> entries = await SearchAsync(address.Raw, ct).ConfigureAwait(false);
    if (!entries.IsSuccess)
    {
      return Result.Failure<SkillAddress>(entries.Error);
    }

    SkillsShEntry? best = entries.Value.Count > 0 ? entries.Value[0] : null;
    return best is null
        ? Result.Failure<SkillAddress>(new DomainError("EntryNotFound", $"No skills.sh entry named '{address.Raw}' was found."))
        : SkillAddress.Create(best.Address);
  }

  private Result<string> ResolveTarget(string? explicitTarget)
  {
    if (explicitTarget is not null)
    {
      return ResolveDirectory(explicitTarget);
    }

    string? preferred = defaultTargetResolver();
    return preferred is not null
        ? ResolveDirectory(preferred)
        : NoTarget();
  }

  private string ResolveTargetDirOrNull(string? explicitTarget)
  {
    Result<string> r = ResolveTarget(explicitTarget);
    return r.IsSuccess ? r.Value : string.Empty;
  }

  private static Result<string> NoTarget() => Result.Failure<string>(NoTargetError());

  private static DomainError NoTargetError() => new("NoTarget",
      "No install target: pass target (global|workspace) or set the skill_registry:default_target preference. Both are unset.");

  private Result<string> ResolveDirectory(string scope)
  {
    IReadOnlyList<SkillDirectory> dirs = configuredDirectoriesResolver();
    return dirs.Count == 0 ? NoTarget() : DirectoryForScope(dirs, scope);
  }

  /// <summary>The first configured directory whose own scope matches the requested one.
  ///     A scope with no configured directory is a named failure naming the scope - never
  ///     another scope's directory.</summary>
  private static Result<string> DirectoryForScope(IReadOnlyList<SkillDirectory> dirs, string scope)
  {
    SkillDirectoryScope wanted = scope == "global" ? SkillDirectoryScope.Global : SkillDirectoryScope.Workspace;
    SkillDirectory? hit = dirs.FirstOrDefault(d => d.Scope == wanted);
    return hit is not null
        ? Result.Success(hit.Path)
        : Result.Failure<string>(new DomainError("NoTarget",
            $"No {scope} skill directory is configured: add one in Settings, or install into the other scope."));
  }

  private async Task<Result<string>> RemoveExactAsync(string path, CancellationToken ct)
  {
    return Directory.Exists(path)
        ? await registry.RemoveAsync(path, ct).ConfigureAwait(false)
        : Result.Failure<string>(new DomainError("SkillNotFound", $"No installed skill folder at '{path}'."));
  }

  /// <summary>One line per rule: the rule, how many findings it produced, and the first few
  ///     places it fired. A repository that ships a corpus of files produces hundreds of
  ///     findings, and a wall of lines is a question the user cannot read.</summary>
  private static string RenderFindings(IReadOnlyList<ScanFinding> findings) =>
      string.Join("\n", findings
          .GroupBy(f => (f.Severity, f.Rule))
          .Select(group =>
          {
            List<string> places = [.. group.Select(f => $"{f.FilePath}:{f.LineNumber}").Distinct().Take(3)];
            string more = group.Count() > places.Count ? ", ..." : string.Empty;
            return $"[scan] {group.Key.Severity} {group.Key.Rule} x{group.Count()}: {string.Join(", ", places)}{more}";
          }));

}
