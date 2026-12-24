using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>The narration seam over the session's model provider: the change is put to the
///     session model in one short request, the answer is the words, and nothing about the
///     session's conversation or provider changes.</summary>
public class ModelChangeNarratorTests
{
  private static readonly ModelConfig Session = new("vendor/session-model", 4096, 0.2f, 128000);

  private static ChangeNarrationRequest Request() => new("app pid 1234 window 77", "w-1",
      [new NarratedElement("Text", "Saved")], [new NarratedElement("Text", "Saving...")], false);

  [Fact]
  public async Task Narrate_AsksTheSessionModelAndReturnsItsWords()
  {
    RecordingProvider provider = new(new ModelResponse("a Saved label appeared", []));
    ModelChangeNarrator narrator = new(() => Session, provider);
    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Equal("a Saved label appeared", outcome.Words);
    Assert.Null(outcome.Problem);
    Assert.Equal("vendor/session-model", provider.SentConfig!.ModelId);
  }

  [Fact]
  public async Task Narrate_PutsWhatAppearedAndDisappearedInTheRequest()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => Session, provider);
    _ = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    string sent = provider.SentRequest!.Messages[0].Content;
    Assert.Contains("Saved", sent, StringComparison.Ordinal);
    Assert.Contains("Saving...", sent, StringComparison.Ordinal);
    Assert.Contains("app pid 1234 window 77", sent, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Narrate_PutsThePixelChangeInTheRequest()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => Session, provider);
    ChangeNarrationRequest request = new("app pid 1234 window 77", "w-2", [], [], false, 0.25);
    _ = await narrator.NarrateAsync(request, TestContext.Current.CancellationToken);
    string sent = provider.SentRequest!.Messages[0].Content;
    Assert.Contains("25%", sent, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Narrate_CapsTheAnswerBudgetAndAsksForNoReasoning()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => Session, provider);
    _ = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Equal(600, ModelChangeNarrator.NarrationMaxTokens);
    Assert.True(provider.SentConfig!.MaxTokens <= ModelChangeNarrator.NarrationMaxTokens);
    Assert.Equal(ReasoningEffort.None, provider.SentConfig.Effort);
  }

  [Fact]
  public async Task Narrate_ConfiguredNarrationModel_IsAskedThroughTheSameProvider()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => Session, provider, new ModelSelectionEntry("vendor/cheap-model"));
    _ = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Equal("vendor/cheap-model", provider.SentConfig!.ModelId);
  }

  [Fact]
  public async Task Narrate_NoSessionModelYet_IsNothingToSayWithoutACall()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => null, provider);
    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Null(outcome.Words);
    Assert.Null(outcome.Problem);
    Assert.Equal(0, provider.CallCount);
  }

  [Fact]
  public async Task Narrate_ProviderFailure_IsANamedProblem()
  {
    RecordingProvider provider = new(Result.Failure<ModelResponse>(new DomainError("ProviderError", "down")));
    ModelChangeNarrator narrator = new(() => Session, provider);
    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Null(outcome.Words);
    Assert.Equal("down", outcome.Problem);
  }

  [Fact]
  public async Task Narrate_BlankAnswer_IsANamedProblem()
  {
    RecordingProvider provider = new(new ModelResponse("   ", []));
    ModelChangeNarrator narrator = new(() => Session, provider);
    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Null(outcome.Words);
    Assert.NotNull(outcome.Problem);
  }

  [Fact]
  public async Task Narrate_ReasoningOnlyAnswer_NamesTheReasoningAsTheProblem()
  {
    RecordingProvider provider = new(new ModelResponse(null, [], FinishReason.Length)
    {
      Reasoning = "weighing what changed",
    });
    ModelChangeNarrator narrator = new(() => Session, provider);
    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Null(outcome.Words);
    Assert.Contains("reasoning", outcome.Problem!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Narrate_AnswerCutOffBeforeItsSentence_NamesTheTokenBudget()
  {
    RecordingProvider provider = new(new ModelResponse(null, [], FinishReason.Length));
    ModelChangeNarrator narrator = new(() => Session, provider);
    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Null(outcome.Words);
    Assert.Contains("tokens", outcome.Problem!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Narrate_NarrationModelOnAnotherVendor_IsAskedThroughThatVendorsProvider()
  {
    RecordingProvider session = new(new ModelResponse("session words", []));
    RecordingProvider local = new(new ModelResponse("local words", []));
    ModelChangeNarrator narrator = new(() => Session, session,
        new ModelSelectionEntry("ornith/model", ModelVendors.Local), new FixedResolver(local));

    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);

    Assert.Equal("local words", outcome.Words);
    Assert.Equal(0, session.CallCount);
    Assert.Equal("ornith/model", local.SentConfig!.ModelId);
  }

  [Fact]
  public async Task Narrate_NarrationModelOnAVendorThisSessionCannotReach_IsANamedProblem()
  {
    RecordingProvider session = new(new ModelResponse("session words", []));
    ModelChangeNarrator narrator = new(() => Session, session,
        new ModelSelectionEntry("ornith/model", ModelVendors.Local));

    NarrationOutcome outcome = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);

    Assert.Null(outcome.Words);
    Assert.Contains("vendor", outcome.Problem!, StringComparison.Ordinal);
    Assert.Equal(0, session.CallCount);
  }

  private sealed class FixedResolver(IModelProvider provider) : IModelProviderResolver
  {
    public Result<IModelProvider> Resolve(string vendorId, ModelConfig config)
        => Result.Success(provider);

    public Result<IModelCatalog> Catalog(string vendorId)
        => Result.Failure<IModelCatalog>(new DomainError("NoCatalog", "this fake serves no catalog."));
  }

  private sealed class RecordingProvider : IModelProvider
  {
    private readonly Result<ModelResponse> _answer;

    public RecordingProvider(ModelResponse answer) => _answer = Result.Success(answer);

    public RecordingProvider(Result<ModelResponse> answer) => _answer = answer;

    public int CallCount { get; private set; }

    public ModelConfig? SentConfig { get; private set; }

    public ModelRequest? SentRequest { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      CallCount++;
      SentConfig = config;
      SentRequest = request;
      return Task.FromResult(_answer);
    }
  }
}
