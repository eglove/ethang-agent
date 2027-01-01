using System.Diagnostics;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed class ExecTool(IExecEngine engine, ExecOptions options,
    IExecActivitySink activity) : ITool, IToolCallIdentifiable, IToolCallArgumentsTemplate
{
  public const string ToolName = "exec";

  private readonly IExecEngine _engine = engine ?? throw new ArgumentNullException(nameof(engine));
  private readonly ExecOptions _options = options ?? throw new ArgumentNullException(nameof(options));
  private readonly IExecActivitySink _activity = activity ?? throw new ArgumentNullException(nameof(activity));

  /// <summary>The SEMANTIC call identity for repeat-guard observation (issue #124,
  ///     2026-10-15 incident): the program body alone. The envelope's title and
  ///     timeoutSeconds are transport metadata the model free-varies; keying identity on
  ///     the raw arguments let one identical successful call run 195 times while the
  ///     guard saw only fresh calls. Malformed arguments parse to null — the caller
  ///     falls back to the raw arguments and the guard behaves as before.</summary>
  public static string? CallIdentity(string jsonArguments)
  {
    ArgumentNullException.ThrowIfNull(jsonArguments);
    try
    {
      using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(jsonArguments);
      return doc.RootElement.ValueKind is System.Text.Json.JsonValueKind.Object
              && doc.RootElement.TryGetProperty("program", out System.Text.Json.JsonElement program)
              && program.ValueKind is System.Text.Json.JsonValueKind.String
          ? program.GetString()
          : null;
    }
    catch (System.Text.Json.JsonException)
    {
      Result<ExecCallTemplate> template = ExecCallTemplate.Parse(jsonArguments);
      return template.IsSuccess ? template.Value.Program : null;
    }
  }

  /// <summary>The canonical JSON arguments when <paramref name="rawArguments"/> was written as the
  ///     exec markdown template; the raw text unchanged when it already is JSON or is not a valid
  ///     template (the tool's own parser reports that case).</summary>
  public string NormalizeArguments(string rawArguments)
  {
    ArgumentNullException.ThrowIfNull(rawArguments);
    if (rawArguments.TrimStart().StartsWith('{', StringComparison.Ordinal))
    {
      return rawArguments;
    }

    Result<ExecCallTemplate> template = ExecCallTemplate.Parse(rawArguments);
    return template.IsSuccess ? template.Value.ToJson() : rawArguments;
  }

  public ToolDefinition Definition { get; } = new(
      ToolName,
      """
        Execute a C# program in the agent workspace. THIS IS THE ONLY TOOL: every other capability (read, write, edit, web_fetch, mcp, docx, pdf, ...) is reached as Tools.* inside the program — find one with Tools.Search("what you want to do") and read its contract with Tools.Describe("<name>").

        WRITE THE ARGUMENTS AS THIS MARKDOWN TEMPLATE, literally — the program needs no JSON escaping (quotes, backslashes, tabs and newlines are written as-is):

        ---
        title: <short imperative label, for example count failing tests>
        timeoutSeconds: <whole seconds, 1..3600>
        ---
        ```csharp
        <the C# program text>
        ```

        The title names this run for the session UI; it is not the program text. timeoutSeconds is the only execution budget: the call fails with Error [ToolTimeout] if it exceeds this budget. Return a value for the result (strings verbatim, other objects one-line JSON); call Output() for intermediate output; Console.WriteLine() is also captured. Shell(exe, args...) spawns a process with no shell intermediary. If the program itself contains a line of triple backticks, fence it with a longer run of backticks. skill_view("exec-guide") carries the full contract.
        """,
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
            new ToolParameter("title", ToolParameterType.Text,
                "Template front matter 'title': a short imperative label naming this run for the transcript's tool card (for example: count failing tests). Not the program text."),
            new ToolParameter("program", ToolParameterType.Text,
                "Template fenced code block: the C# program text, written literally with no JSON escaping."),
      ],
      ["timeoutSeconds", "title", "program"]);

  string? IToolCallIdentifiable.CallIdentity(string jsonArguments) => CallIdentity(jsonArguments);

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    string arguments = NormalizeArguments(input.JsonArguments);
    Result<ExecToolInput> parsed = ExecToolInput.Create(arguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(new ToolResult($"Error [{parsed.Error.Code}]: {parsed.Error.Message}", true));
    }

    Result<ExecProgram> program = ExecProgram.Create(parsed.Value.Program, _options);
    if (!program.IsSuccess)
    {
      return Task.FromResult(new ToolResult($"exec error [{program.Error.Code}]: {program.Error.Message}", true));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, arguments);
    if (!budget.IsSuccess)
    {
      return Task.FromResult(new ToolResult($"Error [{budget.Error.Code}]: {budget.Error.Message}", true));
    }

    // The printed-output record is created HERE, before the run starts, so the budget
    // wrapper can still report what the program printed after it abandons the run.
    ExecOutputProgress progress = new();
    ExecProgram exec = program.Value with { Budget = budget.Value.Timeout, Progress = progress };
    string title = parsed.Value.Title;
    return ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token =>
        RunAsync(exec, title, budget.Value.Timeout, token), progress, ct);
  }

  private async Task<ToolResult> RunAsync(ExecProgram exec, string title, TimeSpan budget, CancellationToken ct)
  {
    Result<IReadOnlyList<ExecParseError>> parse = await _engine.ValidateAsync(exec, ct).ConfigureAwait(false);
    if (!parse.IsSuccess)
    {
      return new ToolResult($"Error [{parse.Error.Code}]: {parse.Error.Message}", true);
    }

    if (parse.Value.Count > 0)
    {
      IReadOnlyList<string> hints = ExecParseHints.Analyze(exec.Text, parse.Value);
      return ExecResultFormatter.ParseErrors(parse.Value, hints);
    }

    long started = Stopwatch.GetTimestamp();
    ExecRunResult run = await _engine.ExecuteAsync(exec, ct).ConfigureAwait(false);
    TimeSpan elapsed = Stopwatch.GetElapsedTime(started);

    // The cost rides the RESULT, not an ambient observer: this tool is a process-wide
    // singleton shared by every session in a host, so per-session state on it would
    // leak between them. A run that never reached execution reports no cost.
    ExecCost? cost = run.Status == ExecRunStatus.Completed
        ? new ExecCost(elapsed, budget)
        : null;
    ToolResult result = ExecResultFormatter.Format(run, title, exec, cost);
    await _activity.RecordAsync(new ExecActivity(
        exec.Text.Length > 80 ? exec.Text[..80] : exec.Text,
        run.Status,
        run.Output.Length,
        elapsed,
        result.IsError), ct).ConfigureAwait(false);
    return result;
  }
}
