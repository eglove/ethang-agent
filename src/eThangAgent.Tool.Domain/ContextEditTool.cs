using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Fine-grained conversation-context edits: List renders the trimmable tool
///     results with the ordinals Trim names and the message positions Remove and
///     Shorten name, Remove deletes selected messages (whole tool-call/result pairs
///     together), Shorten replaces one message's content in place, and Trim replaces
///     selected tool results with relocation markers. Mutations return the verbatim sentinel
///     '[context: shrank N message(s) ...]' — the loop's persistence contract for
///     replacing the transcript. Errors begin with 'Error [Code]:' and leave the
///     conversation untouched.</summary>
public sealed class ContextEditTool(IConversationContextService service) : ITool
{
  private const string ActionName = "action";
  private const string SelectionName = "selection";
  private const string TextName = "text";

  private readonly IConversationContextService _service = service ?? throw new ArgumentNullException(nameof(service));

  public ToolDefinition Definition { get; } = new(
      "context_edit",
      "Manage this conversation's own context. timeoutSeconds and action are mandatory: " +
      "action is List, Remove, Shorten, or Trim (any case). " +
      "LIST shows what can be trimmed - one line per trimmable tool result, biggest " +
      "first: 'rN' (the ordinal Trim names), 'msg M' (the message position Remove and " +
      "Shorten name), the tool, its size in estimated tokens, and the arguments that " +
      "identify it. At most 40 rows are rendered; when more exist the header states how " +
      "many were omitted and the size range among them, so 'above N' is usable without " +
      "seeing them. Run List before choosing. " +
      "TRIM replaces the selected tool results' content with a one-line marker naming " +
      "what produced it and how to re-fetch it - nothing is deleted, so this is the safe " +
      "way to reclaim context. selection is 'r3', 'r3,r7', 'r3-r12', 'last N', " +
      "'above N' (every result outside the most recent 5 whose estimated token size is " +
      "at least N, so 'above 500' means the same thing as the listing's '~N tok' column), " +
      "'all' (every trimmable result outside the most recent 5), or omitted for that same " +
      "set. 'above 0' and 'all' select the same results. Anything selected that cannot be " +
      "trimmed is skipped and named in the result; the rest still trims. " +
      "REMOVE deletes the selected messages: selection is 'last N' or 'S..E' (1-based " +
      "message positions; a bare 'S' means S..S). Tool calls and their results are " +
      "removed together - removing one side fails with UnansweredToolCall / " +
      "DanglingToolResult, and removing the first message fails with OrphanHead. " +
      "SHORTEN replaces ONE message's content in place (same message-position syntax; a " +
      "multi-message selection fails with AmbiguousSelection): 'text' is the replacement " +
      "- role, tool-call pairing, and timestamps stay intact. " +
      "A successful mutation returns '[context: shrank N message(s) ...]'; a selection " +
      "naming nothing fails with NothingSelected; an unparseable selection fails with " +
      "InvalidSelection; an out-of-bounds range fails with PositionOutOfRange. Errors " +
      "begin with `Error [Code]:`. The conversation is never emptied and never left " +
      "protocol-invalid. WHEN TO COMPACT (grand-plan guidance): shrink at a milestone - a sub-task that has " +
      "closed (a decision made, a file finished, a step completed) or a stretch of " +
      "redundant exploration - never mid-exploration, while you are still actively " +
      "searching for an answer: a premature shrink freezes your current leads into the " +
      "kept summary and you will re-tread the same dead ends. WHAT TO PRESERVE: keep " +
      "concrete identifiers - numbers, dates, paths, names, ids - they cannot be " +
      "re-derived from a summary.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter(ActionName, ToolParameterType.Text,
              "List, Remove, Shorten, or Trim (any case)."),
          new ToolParameter(SelectionName, ToolParameterType.Text,
              "Trim: 'r3', 'r3,r7', 'r3-r12', 'last N', 'above N', 'all', or omitted for " +
              "all but the last 5. Remove and Shorten: 'last N', 'S..E', or a message position."),
          new ToolParameter(TextName, ToolParameterType.Text,
              "Shorten only: the replacement content for the selected message. Non-empty."),
      ],
      ["timeoutSeconds", "action"],
      Keywords: ["trim context", "context window", "conversation context", "remove message", "shorten context"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ContextEditInput> parsed = ContextEditInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, _ => Task.FromResult(Run(parsed.Value)), ct);
  }

  private ToolResult Run(ContextEditInput input)
    => input.Action switch
    {
      ContextEditAction.List => new ToolResult(_service.ListTrimmable(), false),
      ContextEditAction.Remove => ToResult(_service.Remove(input.Selection!)),
      ContextEditAction.Shorten => ToResult(_service.Shorten(input.Selection!, input.Text!)),
      ContextEditAction.Trim => ToResult(_service.TrimToolResults(input.Selection!)),
      // Unnamed enum values cannot occur.
      _ => throw new InvalidOperationException("Unknown context_edit action."),
    };

  /// <summary>Renders a service result: success verbatim, failure as the canonical
  ///     'Error [Code]: message' line.</summary>
  private static ToolResult ToResult(Result<string> result)
      => result.IsSuccess ? new ToolResult(result.Value, false) : Err(result.Error);

  private static ToolResult Err(DomainError error)
      => new($"Error [{error.Code}]: {error.Message}", true);
}
