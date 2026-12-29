using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.ToolDomain;

/// <summary>The deterministic description linter as a read-only tool: no store,
/// no model — one freshness-resolving catalog lookup and the documented trigger
/// rules. The result names the source the description was read from.</summary>
public sealed class SkillLintTool(ISkillCatalog catalog) : ITool
{
  private readonly ISkillCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

  public ToolDefinition Definition { get; } = new(
      "skill_lint",
      "Check one skill's description against the documented trigger rules — third person; " +
      "what it does AND when to use it; front-loaded key terms. timeoutSeconds and name are " +
      "mandatory: name is the exact skill name as listed by skill_list. Read-only. " +
      "The description is read from the skill's source as it stands at the moment of the call, " +
      "so an edit on disk is linted without a reload. " +
      "Output: `[skill-lint] '<name>' (<source>) clean`, or a `[skill-lint] '<name>' (<source>) " +
      "has <N> finding(s):` header followed by one `[lint] <rule>: <message>` line per finding, " +
      "where <source> is `builtin` or the directory the skill was loaded from. Errors begin with " +
      "`Error [Code]:` — including `Error [SkillNotFound]:` when no skill has that name.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("name", ToolParameterType.Text,
              "Exact skill name from skill_list."),
      ],
      ["timeoutSeconds", "name"],
      Keywords: ["lint skill", "check skill", "skill description", "trigger rules"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<SkillViewInput> parsed = SkillViewInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token =>
        LintAsync(parsed.Value.Name, token), ct);
  }

  private async Task<ToolResult> LintAsync(string name, CancellationToken ct)
  {
    Result<SkillDefinition> resolved = await _catalog.GetFreshAsync(name, ct).ConfigureAwait(false);
    return resolved.IsSuccess
        ? LintResult(resolved.Value)
        : Err(resolved.Error);
  }

  /// <summary>The source a description was read from: the directory a file skill was
  ///     loaded from, or the source label when the skill carries no origin.</summary>
  private static string SourceLabelFor(SkillDefinition skill) =>
      skill.Source == SkillSource.File && !string.IsNullOrEmpty(skill.Origin)
          ? skill.Origin
          : SkillListTool.SourceLabel(skill.Source);

  private static ToolResult LintResult(SkillDefinition skill)
  {
    string header = $"[skill-lint] '{skill.Name}' ({SourceLabelFor(skill)})";
    IReadOnlyList<SkillDescriptionFinding> findings = SkillDescriptionLinter.Lint(skill.Description);
    if (findings.Count == 0)
    {
      return new ToolResult(header + " clean", false);
    }

    string body = string.Join("\n", findings.Select(f => $"[lint] {f.Rule}: {f.Message}"));
    return new ToolResult($"{header} has {findings.Count} finding(s):\n{body}", false);
  }

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
