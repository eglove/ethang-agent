using System.Net;
using System.Text;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it
// JSON002 fires only in the format/IDE host, which cannot see that these literals are wire
// fixtures under test - the pragma pair is the repo's named decision for hand-written shapes.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.Local.ACL.Tests;

/// <summary>The models a local server serves. LM Studio publishes two lists and they answer
///     different questions: <c>/v1/models</c> is the OpenAI-compatible id list, and
///     <c>/api/v0/models</c> is LM Studio's own list carrying the facts a selector needs -
///     context length, whether the model is a chat model or an embedding model, and whether it
///     accepts images.
///     <para>THE RICH LIST IS PREFERRED AND THE POOR ONE IS THE FALLBACK, because a server that
///     is not LM Studio serves only the compatible list, and a catalog that demanded the rich
///     one would report such a server as broken.</para></summary>
public class LocalModelCatalogTests
{
  private const string RichList = """
    {
      "data": [
        { "id": "qwen4-35b-a3b", "object": "model", "type": "vlm", "publisher": "unsloth",
          "arch": "qwen4exp", "compatibility_type": "gguf", "quantization": "Q3_K_XL",
          "state": "loaded", "max_context_length": 1048576, "loaded_context_length": 500224 },
        { "id": "text-embedding-nomic-embed-text-v1.5", "object": "model", "type": "embeddings",
          "publisher": "nomic-ai", "arch": "nomic-bert", "compatibility_type": "gguf",
          "quantization": "Q4_K_M", "state": "not-loaded", "max_context_length": 2048 }
      ],
      "object": "list"
    }
    """;

  private const string CompatibleList = """
    {
      "data": [
        { "id": "qwen4-35b-a3b", "object": "model", "owned_by": "organization_owner" },
        { "id": "text-embedding-nomic-embed-text-v1.5", "object": "model", "owned_by": "organization_owner" }
      ],
      "object": "list"
    }
    """;

  private static LocalServerConfiguration Configuration() => new("http://127.0.0.1:1234");

  private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
  {
    Content = new StringContent(body, Encoding.UTF8, "application/json"),
  };

  /// <summary>A handler that answers the rich list and refuses the compatible one, so a test
  ///     can prove which list the catalog read.</summary>
  private static FakeHttpMessageHandler RichOnly() => new(request =>
      request.RequestUri!.AbsolutePath.Contains("/api/v0/models", StringComparison.Ordinal)
          ? Json(RichList)
          : new HttpResponseMessage(HttpStatusCode.NotFound));

  /// <summary>A handler that refuses the rich list and answers the compatible one.</summary>
  private static FakeHttpMessageHandler CompatibleOnly() => new(request =>
      request.RequestUri!.AbsolutePath.Contains("/api/v0/models", StringComparison.Ordinal)
          ? new HttpResponseMessage(HttpStatusCode.NotFound)
          : Json(CompatibleList));

  [Fact]
  public async Task TheRichList_SizesEachModelAndExcludesTheOnesThatAreNotChatModels()
  {
    LocalModelCatalog catalog = new(new HttpClient(RichOnly()), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    ModelProviderEntry chat = Assert.Single(read.ValueOrNull!);
    Assert.Equal("qwen4-35b-a3b", chat.ModelId);
    Assert.Equal(1_048_576, chat.ContextLength);
    Assert.True(chat.SupportsToolUse);
    Assert.True(chat.SupportsVision);
    Assert.True(chat.SupportsTextOutput);
    Assert.Equal(ModelVendors.Local, chat.ProviderName);
  }

  [Fact]
  public async Task ATextOnlyChatModel_IsNotClaimedToAcceptImages()
  {
    const string textOnly = """
      { "data": [ { "id": "llama-3.1-8b-instruct", "type": "llm", "max_context_length": 131072 } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(new FakeHttpMessageHandler(_ => Json(textOnly))),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    ModelProviderEntry entry = Assert.Single(read.ValueOrNull!);
    Assert.False(entry.SupportsVision);
    Assert.Equal(131_072, entry.ContextLength);
  }

  [Fact]
  public async Task AServerWithoutTheRichList_IsReadFromTheCompatibleOne()
  {
    LocalModelCatalog catalog = new(new HttpClient(CompatibleOnly()), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["qwen4-35b-a3b", "text-embedding-nomic-embed-text-v1.5"],
        read.ValueOrNull!.Select(entry => entry.ModelId));
  }

  [Fact]
  public async Task AServerThatAnswersNeitherList_IsANamedFailure_NotAnEmptyCatalog()
  {
    LocalModelCatalog catalog = new(new HttpClient(new FakeHttpMessageHandler(_ =>
        new HttpResponseMessage(HttpStatusCode.InternalServerError))), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.False(read.IsSuccess);
    Assert.Equal("CatalogUnavailable", read.Error.Code);
  }

  [Fact]
  public async Task AServerThatIsNotRunning_IsANamedFailureNamingTheAddress()
  {
    LocalModelCatalog catalog = new(new HttpClient(new FakeHttpMessageHandler(_ =>
        throw new HttpRequestException("connection refused"))),
        new LocalServerConfiguration("http://127.0.0.1:1234"));

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.False(read.IsSuccess);
    Assert.Contains("127.0.0.1:1234", read.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ASecondReadInsideTheWindow_MakesNoHttpCall()
  {
    FakeHttpMessageHandler handler = RichOnly();
    LocalModelCatalog catalog = new(new HttpClient(handler), Configuration());

    _ = await catalog.GetAsync(TestContext.Current.CancellationToken);
    int afterFirst = handler.CallCount;
    _ = await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(afterFirst, handler.CallCount);
  }

  [Fact]
  public async Task ARefresh_ReadsTheServerAgain_SoAModelLoadedSinceIsListed()
  {
    FakeHttpMessageHandler handler = RichOnly();
    LocalModelCatalog catalog = new(new HttpClient(handler), Configuration());

    _ = await catalog.GetAsync(TestContext.Current.CancellationToken);
    int afterFirst = handler.CallCount;
    _ = await catalog.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.True(handler.CallCount > afterFirst);
  }

  /// <summary>llama.cpp's own <c>/v1/models</c> answer, as its server README documents it: the
  ///     per-model metadata under <c>meta</c> and what the model can read and write under
  ///     <c>architecture</c>.</summary>
  private const string LlamaCppCompatibleList = """
    {
      "object": "list",
      "data": [
        {
          "id": "../models/Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf",
          "object": "model",
          "architecture": { "input_modalities": ["text"], "output_modalities": ["text"] },
          "created": 1735142223,
          "owned_by": "llamacpp",
          "meta": {
            "vocab_type": 2, "n_vocab": 128256, "n_ctx_train": 131072,
            "n_embd": 4096, "n_params": 8030261312, "size": 4912898304
          }
        }
      ]
    }
    """;

  /// <summary>A handler that refuses the rich list and answers the compatible one with the body
  ///     given, so a test reads the compatible list's own facts.</summary>
  /// <param name="body">The compatible list's body.</param>
  private static FakeHttpMessageHandler CompatibleServing(string body) => new(request =>
      request.RequestUri!.AbsolutePath.Contains("/api/v0/models", StringComparison.Ordinal)
          ? new HttpResponseMessage(HttpStatusCode.NotFound)
          : Json(body));

  [Fact]
  public async Task TheCompatibleList_CarriesTheWindowLlamaCppPublished()
  {
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(LlamaCppCompatibleList)),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    ModelProviderEntry entry = Assert.Single(read.ValueOrNull!);
    Assert.Equal("../models/Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf", entry.ModelId);
    Assert.Equal(131_072, entry.ContextLength);
    Assert.False(entry.SupportsVision);
    Assert.True(entry.SupportsToolUse);
  }

  [Fact]
  public async Task TheUsableWindow_WinsOverTheTrainedMaximum()
  {
    const string loadedSmaller = """
      { "data": [ { "id": "qwen4-35b-a3b", "meta": { "n_ctx": 8192, "n_ctx_train": 131072 } } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(loadedSmaller)),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(8_192, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task TheRoutersContextLength_IsRead()
  {
    const string router = """
      { "data": [ { "id": "qwen4-35b-a3b", "context_length": 4096 } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(router)), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(4_096, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task VllmsMaxModelLen_IsRead()
  {
    const string vllm = """
      { "data": [ { "id": "Qwen/Qwen3-8B", "max_model_len": 32768 } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(vllm)), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(32_768, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task AModelThatCannotProduceText_IsExcluded()
  {
    const string decision = """
      { "data": [
          { "id": "classifier", "architecture": { "output_modalities": ["decisions"] } },
          { "id": "speaker", "architecture": { "output_modalities": ["audio"] } },
          { "id": "qwen4-35b-a3b", "architecture": { "output_modalities": ["text"] } } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(decision)), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["qwen4-35b-a3b"], read.ValueOrNull!.Select(entry => entry.ModelId));
  }

  [Fact]
  public async Task AnImageInputModel_IsClaimedToAcceptImages()
  {
    const string vision = """
      { "data": [ { "id": "qwen4-vl", "architecture":
          { "input_modalities": ["text", "image"], "output_modalities": ["text"] } } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(vision)), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.True(Assert.Single(read.ValueOrNull!).SupportsVision);
  }

  [Fact]
  public async Task ACompatibleListThatStatesNoWindow_LeavesItUnknown()
  {
    const string bare = """
      { "data": [ { "id": "qwen4-35b-a3b", "object": "model" } ] }
      """;
    LocalModelCatalog catalog = new(new HttpClient(CompatibleServing(bare)), Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(0, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  /// <summary>Ollama's <c>/v1/models</c> answer: ids only, no window stated.</summary>
  private const string OllamaCompatibleList = """
    { "object": "list", "data": [ { "id": "llama3.2:latest", "object": "model", "owned_by": "ollama" } ] }
    """;

  /// <summary>Ollama's <c>/api/show</c> answer: the model's metadata under <c>model_info</c>,
  ///     keyed by the model's architecture.</summary>
  private const string OllamaShow = """
    {
      "model_info": {
        "general.architecture": "llama",
        "llama.context_length": 131072,
        "llama.embedding_length": 4096
      },
      "capabilities": ["completion", "tools"]
    }
    """;

  /// <summary>Ollama's <c>/api/ps</c> answer: the loaded model with the window it is served
  ///     at.</summary>
  private const string OllamaRunning = """
    { "models": [ { "name": "llama3.2:latest", "model": "llama3.2:latest", "context_length": 8192 } ] }
    """;

  /// <summary>A handler for a server that answers the compatible list and the detail endpoints
  ///     with the bodies given. A null body answers that endpoint with 404.</summary>
  /// <param name="show">The <c>/api/show</c> body, or null when the server does not publish it.</param>
  /// <param name="running">The <c>/api/ps</c> body, or null when the server does not publish it.</param>
  private static FakeHttpMessageHandler DetailServing(string? show, string? running) => new(request =>
  {
    string path = request.RequestUri!.AbsolutePath;
    return path switch
    {
      _ when path.Contains("/api/v0/models", StringComparison.Ordinal) =>
          new HttpResponseMessage(HttpStatusCode.NotFound),
      _ when path.Contains("/api/show", StringComparison.Ordinal) => Detail(show),
      _ when path.Contains("/api/ps", StringComparison.Ordinal) => Detail(running),
      _ => Json(OllamaCompatibleList),
    };
  });

  /// <summary>One detail endpoint's answer, or 404 when the server does not publish it.
  ///     </summary>
  /// <param name="body">The body, or null when the endpoint is not published.</param>
  private static HttpResponseMessage Detail(string? body) =>
      body is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(body);

  [Fact]
  public async Task AModelWhoseListStatesNoWindow_GetsItFromTheDetailEndpoint()
  {
    LocalModelCatalog catalog = new(new HttpClient(DetailServing(OllamaShow, running: null)),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(131_072, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task TheDetailRequest_NamesTheModelTheListListed()
  {
    FakeHttpMessageHandler handler = DetailServing(OllamaShow, running: null);
    LocalModelCatalog catalog = new(new HttpClient(handler), Configuration());

    _ = await catalog.GetAsync(TestContext.Current.CancellationToken);

    int index = handler.Requests.FindIndex(request =>
        request.RequestUri!.AbsolutePath.Contains("/api/show", StringComparison.Ordinal));
    Assert.True(index >= 0);
    Assert.Equal(HttpMethod.Post, handler.Requests[index].Method);
    Assert.Contains("llama3.2:latest", handler.Bodies[index], StringComparison.Ordinal);
  }

  [Fact]
  public async Task ALoadedModelsUsableWindow_WinsOverTheTrainedMaximum()
  {
    LocalModelCatalog catalog = new(new HttpClient(DetailServing(OllamaShow, OllamaRunning)),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(8_192, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task ADetailEndpointThatDoesNotAnswer_LeavesTheWindowUnknown()
  {
    LocalModelCatalog catalog = new(new HttpClient(DetailServing(show: null, running: null)),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(0, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task ADetailAnswerThatIsNotJson_LeavesTheWindowUnknown()
  {
    LocalModelCatalog catalog = new(new HttpClient(DetailServing("<html>not json</html>", running: null)),
        Configuration());

    Result<IReadOnlyList<ModelProviderEntry>> read =
        await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.Equal(0, Assert.Single(read.ValueOrNull!).ContextLength);
  }

  [Fact]
  public async Task AListThatStatesTheWindow_MakesNoDetailRequest()
  {
    FakeHttpMessageHandler handler = CompatibleServing(LlamaCppCompatibleList);
    LocalModelCatalog catalog = new(new HttpClient(handler), Configuration());

    _ = await catalog.GetAsync(TestContext.Current.CancellationToken);

    Assert.DoesNotContain(handler.Requests, request =>
        request.RequestUri!.AbsolutePath.Contains("/api/show", StringComparison.Ordinal)
        || request.RequestUri.AbsolutePath.Contains("/api/ps", StringComparison.Ordinal));
  }
}
