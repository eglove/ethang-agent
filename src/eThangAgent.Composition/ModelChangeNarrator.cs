using System.Globalization;
using System.Text;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition;

/// <summary>The narration seam over the session's own model provider: one recorded window
///     change becomes one short request, and the answer is the words the change summary
///     shows. The session model serves unless a narration model is configured, and that
///     model is asked through the same provider, so a session stays on the provider it was
///     opened on.
///     <para>AN ANSWER WITH NO WORDS IS A NAMED PROBLEM: the provider refused, the model
///     spent its budget reasoning, or it replied with nothing. No model serving yet is
///     nothing to say.</para></summary>
public sealed class ModelChangeNarrator(Func<ModelConfig?> currentConfig, IModelProvider provider,
    ModelSelectionEntry? narrationModel = null, IModelProviderResolver? resolver = null) : IChangeNarrator
{
  /// <summary>The most output tokens one narration may spend.</summary>
  public const int NarrationMaxTokens = 600;

  /// <summary>The longest provider message a narration problem carries.</summary>
  private const int ProblemMaxLength = 160;

  private const string Instruction =
      "Describe what changed in a desktop window in one short sentence of plain words, for someone who cannot see the screen. "
      + "Say what the change means for the person using the window. Reply with the sentence only.";

  private readonly Func<ModelConfig?> _currentConfig =
      currentConfig ?? throw new ArgumentNullException(nameof(currentConfig));
  private readonly IModelProvider _provider = provider ?? throw new ArgumentNullException(nameof(provider));
  private readonly IModelProviderResolver? _resolver = resolver;

  /// <inheritdoc />
  public async Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    if (_currentConfig() is not { } session)
    {
      return NarrationOutcome.Nothing;
    }

    ModelRequest ask = new([new Message(Role.User, Describe(request), DateTimeOffset.UtcNow)],
        SystemPrompt: Instruction);
    ModelConfig config = NarrationConfig(session);
    Result<IModelProvider> asked = ProviderFor(config);
    if (!asked.IsSuccess)
    {
      return NarrationOutcome.NoSentence(Bounded(asked.Error.Message));
    }

    Result<ModelResponse> response =
        await asked.Value.SendAsync(config, ask, ct).ConfigureAwait(false);
    return response.IsSuccess
        ? Outcome(response.Value)
        : NarrationOutcome.NoSentence(Bounded(response.Error.Message));
  }

  /// <summary>The provider that serves the narration: the session's own when the choice names
  ///     no vendor, and the vendor's own when it does.</summary>
  /// <param name="config">The narration's model configuration.</param>
  private Result<IModelProvider> ProviderFor(ModelConfig config)
      => (narrationModel?.Vendor, _resolver) switch
      {
        ({ } vendor, { } resolved) => resolved.Resolve(vendor, config),
        ({ } vendor, null) => Result.Failure<IModelProvider>(new DomainError("NarrationVendorUnresolved",
            $"the narration model is served by {vendor}, and this session has no provider for that vendor.")),
        _ => Result.Success(_provider),
      };

  /// <summary>What one answer narrates: its words, or the reason it carries none.</summary>
  /// <param name="answer">The model's answer.</param>
  private static NarrationOutcome Outcome(ModelResponse answer)
      => Words(answer.Content) is { } words
          ? NarrationOutcome.Said(words)
          : NarrationOutcome.NoSentence(NoSentenceReason(answer));

  /// <summary>Why an answer carrying no words carried none.</summary>
  /// <param name="answer">The model's answer.</param>
  private static string NoSentenceReason(ModelResponse answer)
      => (Reasoned: !string.IsNullOrWhiteSpace(answer.Reasoning), answer.FinishReason) switch
      {
        (true, _) => "the model answered with reasoning only and wrote no sentence",
        (_, FinishReason.Length) => "the model ran out of tokens before it wrote a sentence",
        _ => "the model replied with no words",
      };

  /// <summary>A provider message cut to one short line.</summary>
  /// <param name="message">The provider's message.</param>
  private static string Bounded(string message)
      => message.Length <= ProblemMaxLength ? message : message[..ProblemMaxLength] + "…";

  /// <summary>The request's config: the session's own, with the configured narration model
  ///     when one is named, a capped output budget, and no reasoning.</summary>
  private ModelConfig NarrationConfig(ModelConfig session) => session with
  {
    ModelId = narrationModel is { } chosen ? chosen.ModelId : session.ModelId,
    MaxTokens = Math.Min(session.MaxTokens, NarrationMaxTokens),
    Effort = ReasoningEffort.None,
  };

  /// <summary>The answer's words, or null when it carried none.</summary>
  private static string? Words(string? content) =>
      string.IsNullOrWhiteSpace(content) ? null : content.Trim();

  /// <summary>The change as the request states it: the window, the state id, and the
  ///     elements that appeared and disappeared.</summary>
  private static string Describe(ChangeNarrationRequest request)
  {
    StringBuilder text = new();
    _ = text.Append("window: ").Append(request.Window)
        .Append("\nchange: ").Append(request.StateId);
    AppendElements(text, "appeared", request.Added);
    AppendElements(text, "disappeared", request.Removed);
    if (request.RasterChangedFraction is { } fraction)
    {
      _ = text.Append("\npixels: about ")
          .Append(Math.Round(fraction * 100).ToString(CultureInfo.InvariantCulture))
          .Append("% of the window's pixels changed");
    }

    if (request.Transient)
    {
      _ = text.Append("\ntransient: an element appeared and disappeared while the window was not being looked at");
    }

    return text.ToString();
  }

  /// <summary>Appends one labelled list of elements, or nothing when the list is empty.</summary>
  private static void AppendElements(StringBuilder text, string label, IReadOnlyList<NarratedElement> elements)
  {
    if (elements.Count == 0)
    {
      return;
    }

    _ = text.Append('\n').Append(label).Append(':');
    foreach (NarratedElement element in elements)
    {
      _ = text.Append("\n  ").Append(element.Title.Length == 0
          ? element.Role
          : element.Role + " \"" + element.Title + "\"");
    }
  }
}
