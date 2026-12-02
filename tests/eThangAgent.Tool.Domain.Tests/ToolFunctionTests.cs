using System.Text.Json;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The AIFunction adapter: a tool's advertisement reaches the model unaltered, its
///     arguments arrive as the JSON object its own parser reads, and every failure comes back
///     as an Error [Code] string rather than an exception. A throwing tool would fail the whole
///     agent turn, so the adapter is where that is made impossible.</summary>
public class ToolFunctionTests
{
  private const string OnePixelPng =
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

  private static ToolParameter TimeoutParameter() =>
      new(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1);

  private static ToolDefinition TwoParameterDefinition(string description = "Demo tool.") =>
      new("demo", description, [TimeoutParameter(), new ToolParameter("name", ToolParameterType.Text, "The name.")]);

  private static ToolDefinition OneParameterDefinition(ToolParameterType type) =>
      new("demo", "Demo tool.", [new ToolParameter("value", type, "The value.")]);

  private static JsonElement SchemaOf(ITool tool) => ToolFunctionFactory.Create(tool).JsonSchema;

  private static JsonElement Property(JsonElement schema, string name) =>
      schema.GetProperty("properties").GetProperty(name);

  private static string[] RequiredOf(JsonElement schema) =>
      [.. schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()!)];

  private static string[] PropertyNamesOf(JsonElement schema) =>
      [.. schema.GetProperty("properties").EnumerateObject().Select(property => property.Name)];

  // ── advertisement ────────────────────────────────────────────────────────

  [Fact]
  public void Name_Is_The_Tools_Declared_Name() =>
      Assert.Equal("demo", ToolFunctionFactory.Create(new FakeTool(TwoParameterDefinition())).Name);

  [Fact]
  public void Description_Is_The_Tools_Declared_Description_Verbatim()
  {
    // The description is a format contract the model reads: no prefix, suffix, or trimming.
    const string Description = "  Leading and trailing spaces are part of the contract.  ";
    Assert.Equal(Description, ToolFunctionFactory.Create(new FakeTool(TwoParameterDefinition(Description))).Description);
  }

  [Theory]
  [InlineData(ToolParameterType.Text, "string")]
  [InlineData(ToolParameterType.TextArray, "array")]
  [InlineData(ToolParameterType.WholeNumber, "integer")]
  [InlineData(ToolParameterType.Flag, "boolean")]
  [InlineData(ToolParameterType.ObjectValue, "object")]
  [InlineData(ToolParameterType.ObjectArray, "array")]
  public void JsonSchema_Names_The_Json_Type_Each_Parameter_Type_Maps_To(
      ToolParameterType type, string jsonType)
  {
    JsonElement schema = SchemaOf(new FakeTool(OneParameterDefinition(type)));
    Assert.Equal(jsonType, Property(schema, "value").GetProperty("type").GetString());
  }

  [Theory]
  [InlineData(ToolParameterType.TextArray, "string")]
  [InlineData(ToolParameterType.ObjectArray, "object")]
  public void JsonSchema_Array_Parameters_Declare_Their_Item_Type(
      ToolParameterType type, string itemType)
  {
    JsonElement schema = SchemaOf(new FakeTool(OneParameterDefinition(type)));
    Assert.Equal(itemType, Property(schema, "value").GetProperty("items").GetProperty("type").GetString());
  }

  [Fact]
  public void JsonSchema_Required_Is_Exactly_The_Declared_Required_Parameters()
  {
    JsonElement schema = SchemaOf(new FakeTool(TwoParameterDefinition()));
    Assert.Equal(["timeoutSeconds", "name"], RequiredOf(schema));
  }

  [Fact]
  public void JsonSchema_Omits_Parameters_The_Tool_Does_Not_Require()
  {
    ToolDefinition definition = new("demo", "Demo tool.",
        [TimeoutParameter(), new ToolParameter("name", ToolParameterType.Text, "The name.")],
        [ToolTimeout.ParameterName]);
    JsonElement schema = SchemaOf(new FakeTool(definition));

    Assert.Equal([ToolTimeout.ParameterName], RequiredOf(schema));
    Assert.Equal(["timeoutSeconds", "name"], PropertyNamesOf(schema));
    Assert.Equal("The name.", Property(schema, "name").GetProperty("description").GetString());
  }

  [Fact]
  public void JsonSchema_Advertises_TimeoutSeconds_As_A_Required_Integer()
  {
    JsonElement schema = SchemaOf(new FakeTool(TwoParameterDefinition()));
    JsonElement timeout = Property(schema, ToolTimeout.ParameterName);

    Assert.Equal("integer", timeout.GetProperty("type").GetString());
    Assert.Equal(1, timeout.GetProperty("minimum").GetInt32());
    Assert.Contains(ToolTimeout.ParameterName, RequiredOf(schema));
  }

  // ── invocation ───────────────────────────────────────────────────────────

  [Fact]
  public async Task Invoke_Passes_The_Arguments_To_The_Tool_As_The_Same_Json()
  {
    FakeTool tool = new(TwoParameterDefinition());
    object? result = await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x"}"""));

    RawToolInput received = Assert.Single(tool.Calls);
    Assert.Equal("demo", received.Name);
    Assert.True(JsonElement.DeepEquals(
        JsonElement.Parse(received.JsonArguments),
        JsonElement.Parse(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x"}""")));
    Assert.Equal("ok", result);
  }

  [Fact]
  public async Task Invoke_Returns_The_Tools_Content()
  {
    FakeTool tool = new(TwoParameterDefinition(), (_, _) => Task.FromResult(new ToolResult("the answer", false)));
    Assert.Equal("the answer", await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x"}""")));
  }

  [Fact]
  public async Task Invoke_Missing_Timeout_Returns_MissingParameter_And_Never_Runs_The_Tool()
  {
    FakeTool tool = new(TwoParameterDefinition());
    object? result = await Invoke(tool, Args(/*lang=json,strict*/ """{"name":"x"}"""));

    Assert.Empty(tool.Calls);
    Assert.StartsWith("Error [MissingParameter]:", (string)result!, StringComparison.Ordinal);
    Assert.Contains(ToolTimeout.ParameterName, (string)result!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Invoke_Unknown_Parameter_Reaches_The_Model_As_An_Error_String()
  {
    // The adapter forwards every key it is handed — the strict contract is the tool's own
    // parser, and its refusal must arrive as text the model can correct from.
    FakeTool tool = new(TwoParameterDefinition());
    object? result = await Invoke(tool,
        Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x","bogus":1}"""));

    Assert.StartsWith("Error [UnknownParameter]:", (string)result!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Invoke_Tool_That_Throws_Returns_ToolFailure_And_Nothing_Escapes()
  {
    FakeTool tool = new(TwoParameterDefinition(), (_, _) => throw new InvalidOperationException("boom"));
    object? result = await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x"}"""));

    Assert.Equal("Error [ToolFailure]: InvalidOperationException: boom", result);
  }

  [Fact]
  public async Task Invoke_Enforces_The_Budget_And_Returns_The_Timeout_As_Text()
  {
    // The budget is the caller's own timeoutSeconds, enforced around the run: a tool that never
    // settles yields the standard Error [ToolTimeout] result instead of hanging the turn.
    FakeTool tool = new(TwoParameterDefinition(),
        async (_, ct) =>
        {
          await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
          return new ToolResult("unreachable", false);
        });

    object? result = await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":1,"name":"x"}"""));

    Assert.StartsWith("Error [ToolTimeout]:", (string)result!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Invoke_Error_Result_Returns_The_Plain_String()
  {
    FakeTool tool = new(TwoParameterDefinition(), (_, _) => Task.FromResult(
        new ToolResult("Error [NotFound]: no such file", true)));

    // IsError changes nothing about the shape: the model reads the text either way.
    Assert.Equal("Error [NotFound]: no such file",
        await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x"}""")));
  }

  [Fact]
  public async Task Invoke_With_Images_Returns_Text_Then_One_Data_Part_Per_Image()
  {
    FakeTool tool = new(TwoParameterDefinition(), (_, _) => Task.FromResult(
        new ToolResult("shot taken", false, Images: [new ToolResultImage("image/png", OnePixelPng)])));

    object? result = await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"name":"x"}"""));

    List<AIContent> contents = Assert.IsType<List<AIContent>>(result, exactMatch: false);
    Assert.Equal(2, contents.Count);
    Assert.Equal("shot taken", Assert.IsType<TextContent>(contents[0]).Text);
    DataContent image = Assert.IsType<DataContent>(contents[1]);
    Assert.Equal("image/png", image.MediaType);
    Assert.Equal(Convert.FromBase64String(OnePixelPng), image.Data.ToArray());
  }

  // ── the awkward case: a tool that declares no parameters of its own ──────

  private static ToolDefinition NoParameterDefinition() =>
      new("demo", "Demo tool.", [TimeoutParameter()], [ToolTimeout.ParameterName]);

  [Fact]
  public async Task Invoke_Zero_Parameter_Tool_Succeeds_With_Only_A_Timeout()
  {
    FakeTool tool = new(NoParameterDefinition());
    Assert.Equal("ok", await Invoke(tool, Args(/*lang=json,strict*/ """{"timeoutSeconds":5}""")));
  }

  [Fact]
  public async Task Invoke_Zero_Parameter_Tool_Without_A_Timeout_Is_MissingParameter()
  {
    FakeTool tool = new(NoParameterDefinition());
    object? result = await Invoke(tool, Args("{}"));

    Assert.Empty(tool.Calls);
    Assert.StartsWith("Error [MissingParameter]:", (string)result!, StringComparison.Ordinal);
    Assert.Contains(ToolTimeout.ParameterName, (string)result!, StringComparison.Ordinal);
  }

  // ── against a real tool ──────────────────────────────────────────────────

  [Fact]
  public async Task Invoke_Real_Tool_Refuses_An_Undeclared_Key_As_An_Error_String()
  {
    object? result = await Invoke(
        new ReadTool(new UnrootedPathResolver(), new UnusedFiles()),
        Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"path":"a.txt","startLine":1,"endLine":5,"bogus":1}"""));

    Assert.StartsWith("Error [UnknownParameter]:", (string)result!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Invoke_Real_Tool_Receives_The_Arguments_It_Parses()
  {
    CapturingFiles files = new();
    object? result = await Invoke(
        new ReadTool(new UnrootedPathResolver(), files),
        Args(/*lang=json,strict*/ """{"timeoutSeconds":30,"path":"a.txt","startLine":2,"endLine":4}"""));

    Assert.EndsWith("a.txt", files.Path!, StringComparison.Ordinal);
    Assert.Equal(2, files.StartLine);
    Assert.Equal(4, files.EndLine);
    Assert.False(string.IsNullOrEmpty((string)result!));
  }

  // ── advertisement drift, against a real tool ─────────────────────────────

  [Fact]
  public void ReadTool_Schema_Advertises_Exactly_The_Parameters_It_Declares()
  {
    ReadTool tool = new(new UnrootedPathResolver(), new UnusedFiles());
    JsonElement schema = SchemaOf(tool);

    Assert.Equal([.. tool.Definition.Parameters.Select(parameter => parameter.Name)], PropertyNamesOf(schema));
    foreach (ToolParameter parameter in tool.Definition.Parameters)
    {
      AssertParameter(parameter, Property(schema, parameter.Name));
    }

    Assert.Equal(tool.Definition.RequiredParameters, RequiredOf(schema));
  }

  private static void AssertParameter(ToolParameter declared, JsonElement advertised)
  {
    Assert.Equal(declared.Description, advertised.GetProperty("description").GetString());
    Assert.Equal(JsonTypeOf(declared.Type), advertised.GetProperty("type").GetString());
    Assert.Equal(declared.Minimum,
        advertised.TryGetProperty("minimum", out JsonElement minimum) ? minimum.GetInt32() : null);
  }

  private static string JsonTypeOf(ToolParameterType type) => type switch
  {
    ToolParameterType.Text => "string",
    ToolParameterType.TextArray => "array",
    ToolParameterType.WholeNumber => "integer",
    ToolParameterType.Flag => "boolean",
    ToolParameterType.ObjectValue => "object",
    ToolParameterType.ObjectArray => "array",
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown parameter type."),
  };

  // ── helpers ──────────────────────────────────────────────────────────────

  private static ValueTask<object?> Invoke(ITool tool, AIFunctionArguments arguments) =>
      ToolFunctionFactory.Create(tool).InvokeAsync(arguments, TestContext.Current.CancellationToken);

  /// <summary>The argument object as the runtime hands it in: JSON values as the CLR values
  ///     the same JSON deserializes to, so an integer stays an integer.</summary>
  private static AIFunctionArguments Args(string json)
  {
    AIFunctionArguments arguments = [];
    using JsonDocument document = JsonDocument.Parse(json);
    foreach (JsonProperty property in document.RootElement.EnumerateObject())
    {
      arguments[property.Name] = ValueOf(property.Value);
    }

    return arguments;
  }

  private static object? ValueOf(JsonElement element) => element.ValueKind switch
  {
    JsonValueKind.String => element.GetString(),
    JsonValueKind.Number => element.TryGetInt32(out int integer) ? integer : element.GetDouble(),
    JsonValueKind.True => true,
    JsonValueKind.False => false,
    JsonValueKind.Array => element.EnumerateArray().Select(ValueOf).ToList(),
    JsonValueKind.Object => element.EnumerateObject()
        .ToDictionary(property => property.Name, property => ValueOf(property.Value), StringComparer.Ordinal),
    JsonValueKind.Undefined or JsonValueKind.Null => null,
    _ => null,
  };

  /// <summary>A tool whose execution is the strict contract every real tool enforces: an
  ///     undeclared key is refused, and the refusal is a result rather than an exception.</summary>
  private sealed class FakeTool(
      ToolDefinition definition,
      Func<RawToolInput, CancellationToken, Task<ToolResult>>? execute = null) : ITool
  {
    public ToolDefinition Definition { get; } = definition;

    public List<RawToolInput> Calls { get; } = [];

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
    {
      Calls.Add(input);
      return execute is null ? Task.FromResult(Strict(input)) : execute(input, ct);
    }

    private ToolResult Strict(RawToolInput input)
    {
      Result<JsonElement> parsed = ToolArguments.ParseObject(input.JsonArguments);
      if (!parsed.IsSuccess)
      {
        return new ToolResult($"Error [{parsed.Error.Code}]: {parsed.Error.Message}", true);
      }

      DomainError? unknown = ToolArguments.RejectUnknownParameters(parsed.Value,
          [.. Definition.Parameters.Select(parameter => parameter.Name)]);
      return unknown is null
          ? new ToolResult("ok", false)
          : new ToolResult($"Error [{unknown.Code}]: {unknown.Message}", true);
    }
  }

  /// <summary>Records the range the read tool asked for, so a call that reaches the tool is
  ///     distinguishable from one the adapter refused.</summary>
  private sealed class CapturingFiles : IFileSystemAccess
  {
    public string? Path { get; private set; }

    public int StartLine { get; private set; }

    public int EndLine { get; private set; }

    public Task<Result<FileRead>> ReadLinesAsync(
        string path, int startLine, int endLine, CancellationToken ct = default)
    {
      Path = path;
      StartLine = startLine;
      EndLine = endLine;
      return Task.FromResult(Result.Success(new FileRead(["x"], LastLineRead: 1, TotalLines: 1)));
    }

    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default) =>
        throw new NotSupportedException();
  }

  private sealed class UnusedFiles : IFileSystemAccess
  {
    public Task<Result<FileRead>> ReadLinesAsync(
        string path, int startLine, int endLine, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default) =>
        throw new NotSupportedException();
  }
}
