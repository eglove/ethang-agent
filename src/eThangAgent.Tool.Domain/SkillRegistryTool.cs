using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.ToolDomain;

/// <summary>Install, update, or uninstall community skills into a configured
/// skill directory (plan #29 task 9). Action-switch shape (the skill_registry
/// contract): Install requires address; Update requires name + address with
/// force implied; Uninstall requires name. Strict validation; service error
/// codes pass through verbatim.</summary>
public sealed class SkillRegistryTool(SkillRegistryService registry) : ITool
{
  private readonly SkillRegistryService _registry = registry ?? throw new ArgumentNullException(nameof(registry));

  public ToolDefinition Definition { get; } = new(
      "skill_registry",
      "Install from a repository, update an installed skill, or uninstall it. timeoutSeconds and action are " +
      "mandatory: action is exactly Install, Update, or Uninstall (case-sensitive). " +
      "INSTALL UNPACKS A REPOSITORY INTO EVERYTHING IT CARRIES, at one scope: skill folders " +
      "(skills/<name>/SKILL.md subfolders, or a root SKILL.md making the repository one skill named after it) and " +
      "MCP servers (server.json - the MCP registry descriptor, preferred - or mcp.json's mcpServers map). A plugin " +
      "manifest (plugin.json, .claude-plugin) is a packaging format, not an artifact: its skills and servers install " +
      "on their own terms and the manifest is reported as a note. " +
      "Install requires address (owner/repo, owner/repo/skill, an https .git URL, or a skills.sh entry name); " +
      "optional force replaces an existing file-skill folder; optional confirm_findings acknowledges advisory scan " +
      "findings after the user accepted them - BLOCK-level findings always abort the install and are never " +
      "overridable. " +
      "MCP servers are added through the same seam the mcp tool uses, at the same scope: each is connected once and " +
      "must answer with its tool list before it is stored, it is stored approved, and it appears in the MCP Servers " +
      "dialog. A server whose descriptor carries a plugin variable this harness does not define, or whose launch " +
      "cannot connect, is reported and skipped - it never aborts the skills beside it. " +
      "A repository carrying no skill folder needs no configured skill directory; a repository carrying skills " +
      "needs one at the requested scope. " +
      "Update requires name and address (force is implied). Uninstall requires name; when target is omitted both " +
      "configured directories are searched. target is exactly 'global' or 'workspace' wherever present. " +
      "Output lines: '[skill-registry] installed <n> skill(s) into <target>: <names>' when skills landed / " +
      "'[skill-registry] added <n> MCP server(s) at <target>: <names>' when servers landed / " +
      "'[skill-registry] updated <name> in <target>' / '[skill-registry] removed <name> from <target>'; one " +
      "'[note] <text>' line per note; one '[skipped] <name>: <reason>' line per artifact that could not be " +
      "installed; one '[advisory] <Rule> x<n>: <file>:<line>, ...' line per advisory rule confirmed. " +
      "Errors begin with `Error [Code]:` - BlockedContent, AdvisoryFindings, NameCollision, NotInstalled, NoTarget, " +
      "AmbiguousUninstall, SkillNotFound, InvalidAddress, EntryNotFound, InvalidLayout, InstallFailed.",
      [
        new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
        new ToolParameter("action", ToolParameterType.Text, "Exactly Install, Update, or Uninstall (case-sensitive)."),
        new ToolParameter("address", ToolParameterType.Text, "Install/Update: owner/repo, owner/repo/skill, an https .git URL, or a skills.sh entry name."),
        new ToolParameter("name", ToolParameterType.Text, "Update/Uninstall: the installed skill's name."),
        new ToolParameter("target", ToolParameterType.Text, "Optional target scope: exactly 'global' or 'workspace'."),
        new ToolParameter("force", ToolParameterType.Flag, "Install only: replace an existing file-skill folder."),
        new ToolParameter("confirm_findings", ToolParameterType.Flag, "Install only: proceed past advisory scan findings (never past BLOCK)."),
      ],
      ["timeoutSeconds", "action"],
      Keywords: ["install skill", "uninstall skill", "update skill", "repository skills", "install mcp server"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return budget.IsSuccess
        ? ToolExecution.RunAsync(input.Name, budget.Value.Timeout, CoreAsync(input), ct)
        : Task.FromResult(Fail(budget.Error));
  }

  private Func<CancellationToken, Task<ToolResult>> CoreAsync(RawToolInput input) => async token =>
  {
    Result<SkillRegistryAction> action = SkillRegistryInputs.ParseAction(budgetArguments(input));
    return action.IsSuccess
        ? await DispatchAsync(action.Value, input, token).ConfigureAwait(false)
        : Fail(action.Error);
  };

  private async Task<ToolResult> DispatchAsync(
      SkillRegistryAction action, RawToolInput input, CancellationToken token) =>
      action switch
      {
        SkillRegistryAction.Install => await InstallAsync(input, token).ConfigureAwait(false),
        SkillRegistryAction.Update => await UpdateAsync(input, token).ConfigureAwait(false),
        SkillRegistryAction.Uninstall => await UninstallAsync(input, token).ConfigureAwait(false),
        // Unnamed enum values cannot occur.
        _ => throw new InvalidOperationException("Unknown skill_registry action."),
      };

  private static System.Text.Json.JsonElement budgetArguments(RawToolInput input) =>
      System.Text.Json.JsonElement.Parse(input.JsonArguments);

  private async Task<ToolResult> InstallAsync(RawToolInput input, CancellationToken ct)
  {
    System.Text.Json.JsonElement args = budgetArguments(input);
    Result<string?> address = SkillRegistryInputs.ParseAddress(args, required: true);
    Result<string?> target = SkillRegistryInputs.ParseTarget(args, required: false);
    if (!address.IsSuccess)
    {
      return Fail(address.Error);
    }

    if (!target.IsSuccess)
    {
      return Fail(target.Error);
    }

    Result<SkillAddress> parsed = SkillAddress.Create(address.Value ?? string.Empty);
    if (!parsed.IsSuccess)
    {
      return Fail(parsed.Error);
    }

    bool force = SkillRegistryInputs.ParseFlag(args, "force");
    bool confirmed = SkillRegistryInputs.ParseFlag(args, "confirm_findings");
    Result<SkillInstallReport> r = await _registry.InstallAsync(parsed.Value, target.Value, force, confirmed, ct).ConfigureAwait(false);
    return r.IsSuccess ? Ok(RenderReport(r.Value, TargetLabel(input))) : Fail(r.Error);
  }

  private async Task<ToolResult> UpdateAsync(RawToolInput input, CancellationToken ct)
  {
    System.Text.Json.JsonElement args = budgetArguments(input);
    Result<string?> name = SkillRegistryInputs.ParseName(args, required: true);
    Result<string?> address = SkillRegistryInputs.ParseAddress(args, required: true);
    Result<string?> target = SkillRegistryInputs.ParseTarget(args, required: false);
    if (!name.IsSuccess)
    {
      return Fail(name.Error);
    }

    if (!address.IsSuccess)
    {
      return Fail(address.Error);
    }

    if (!target.IsSuccess)
    {
      return Fail(target.Error);
    }

    Result<SkillAddress> parsed = SkillAddress.Create(address.Value ?? string.Empty);
    if (!parsed.IsSuccess)
    {
      return Fail(parsed.Error);
    }

    Result<SkillInstallReport> r = await _registry.UpdateAsync(name.Value ?? string.Empty, parsed.Value, target.Value, ct).ConfigureAwait(false);
    if (!r.IsSuccess)
    {
      return Fail(r.Error);
    }

    string line = $"[skill-registry] updated {name.Value ?? string.Empty} in {TargetLabel(input)}";
    string advisories = RenderAdvisories(r.Value.AdvisoryFindings);
    return Ok(advisories.Length == 0 ? line : line + "\n" + advisories);
  }

  private async Task<ToolResult> UninstallAsync(RawToolInput input, CancellationToken ct)
  {
    System.Text.Json.JsonElement args = budgetArguments(input);
    Result<string?> name = SkillRegistryInputs.ParseName(args, required: true);
    Result<string?> target = SkillRegistryInputs.ParseTarget(args, required: false);
    if (!name.IsSuccess)
    {
      return Fail(name.Error);
    }

    if (!target.IsSuccess)
    {
      return Fail(target.Error);
    }

    Result<string> r = await _registry.UninstallAsync(name.Value ?? string.Empty, target.Value, ct).ConfigureAwait(false);
    return r.IsSuccess
        ? Ok($"[skill-registry] removed {name.Value ?? string.Empty} from {TargetLabel(input)}")
        : Fail(r.Error);
  }

  /// <summary>The install report as output lines: one line per artifact kind that landed, one
  ///     per note, one per artifact that could not be installed, and one per advisory rule.
  ///     A repository is unpacked into whatever it carries, so a single install can produce
  ///     skills, MCP servers, notes, and skipped artifacts at once.</summary>
  private static string RenderReport(SkillInstallReport report, string targetLabel)
  {
    List<string> lines = [];
    if (report.InstalledNames.Count > 0)
    {
      lines.Add($"[skill-registry] installed {report.InstalledNames.Count} skill(s) into {targetLabel}: {string.Join(", ", report.InstalledNames)}");
    }

    if (report.InstalledServers.Count > 0)
    {
      lines.Add($"[skill-registry] added {report.InstalledServers.Count} MCP server(s) at {targetLabel}: {string.Join(", ", report.InstalledServers)}");
    }

    lines.AddRange(report.Notes.Select(note => "[note] " + note));
    lines.AddRange(report.Failures.Select(failure => "[skipped] " + failure));
    string advisories = RenderAdvisories(report.AdvisoryFindings);
    if (advisories.Length > 0)
    {
      lines.Add(advisories);
    }

    return string.Join("\n", lines);
  }

  /// <summary>One line per rule: how many findings it produced and the first few places.
  ///     A repository with a corpus of files produces hundreds of findings, and a wall of
  ///     lines is a question the user cannot read.</summary>
  private static string RenderAdvisories(IReadOnlyList<ScanFinding> findings) =>
      string.Join("\n", findings
          .GroupBy(f => f.Rule)
          .Select(group =>
          {
            List<string> places = [.. group.Select(f => $"{f.FilePath}:{f.LineNumber}").Distinct().Take(3)];
            string more = group.Count() > places.Count ? ", ..." : string.Empty;
            return $"[advisory] {group.Key} x{group.Count()}: {string.Join(", ", places)}{more}";
          }));

  private static string TargetLabel(RawToolInput input)
  {
    Result<string?> target = SkillRegistryInputs.ParseTarget(budgetArguments(input), required: false);
    return target is { IsSuccess: true, Value: not null } ? target.Value : "the resolved target";
  }

  private static ToolResult Ok(string content) => new(content, IsError: false);

  private static ToolResult Fail(DomainError error) => new($"Error [{error.Code}]: {error.Message}", IsError: true);
}
