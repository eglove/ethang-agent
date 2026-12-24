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
    string? words = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Equal("a Saved label appeared", words);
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
    Assert.True(provider.SentConfig!.MaxTokens <= 200);
    Assert.Equal(ReasoningEffort.None, provider.SentConfig.Effort);
  }

  [Fact]
  public async Task Narrate_ConfiguredNarrationModel_IsAskedThroughTheSameProvider()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => Session, provider, "vendor/cheap-model");
    _ = await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken);
    Assert.Equal("vendor/cheap-model", provider.SentConfig!.ModelId);
  }

  [Fact]
  public async Task Narrate_NoSessionModelYet_ReturnsNothingWithoutACall()
  {
    RecordingProvider provider = new(new ModelResponse("words", []));
    ModelChangeNarrator narrator = new(() => null, provider);
    Assert.Null(await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken));
    Assert.Equal(0, provider.CallCount);
  }

  [Fact]
  public async Task Narrate_ProviderFailure_ReturnsNothing()
  {
    RecordingProvider provider = new(Result.Failure<ModelResponse>(new DomainError("ProviderError", "down")));
    ModelChangeNarrator narrator = new(() => Session, provider);
    Assert.Null(await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Narrate_BlankAnswer_ReturnsNothing()
  {
    RecordingProvider provider = new(new ModelResponse("   ", []));
    ModelChangeNarrator narrator = new(() => Session, provider);
    Assert.Null(await narrator.NarrateAsync(Request(), TestContext.Current.CancellationToken));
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
