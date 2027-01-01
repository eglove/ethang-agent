using System.Text.Json;
using CsCheck;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Property tests for the exec arguments template: arbitrary programs written in a
///     fence long enough to enclose them round-trip byte-for-byte; the template and JSON forms
///     of the same call agree; arbitrary text never throws and a parsed template stays in bounds.
///     </summary>
[Trait("Category", "Property")]
public class ExecCallTemplatePropertyTests
{
  private static readonly Gen<string> GenTitle = Gen.OneOf(
      Gen.String[Gen.Char['a', 'z'], 1, 10],
      Gen.Const("run: tests"));

  private static readonly Gen<string> GenLine = Gen.OneOf(
      Gen.Const("```"),
      Gen.Const("````"),
      Gen.Const("var s = \"quoted\";"),
      Gen.Const("\tvar p = @\"C:\\proj\\x\";"),
      Gen.Const("return 42;"),
      Gen.Const(""),
      Gen.String[Gen.Char[' ', '~'], 0, 12]);

  private static readonly Gen<string> GenProgram = GenLine.Array[0, 8]
      .Select(lines => string.Join("\n", lines))
      .Select(program => program.Length == 0 ? "return 0;" : program);

  private static readonly Gen<int> GenTimeout = Gen.Int[1, 3600];

  private static readonly Gen<(string Title, int TimeoutSeconds, string Program)> GenTemplate =
      from title in GenTitle
      from timeoutSeconds in GenTimeout
      from program in GenProgram
      select (title, timeoutSeconds, program);

  private static readonly Gen<string> GenTemplateText =
      GenTemplate.Select(t => Render(t.Title, t.TimeoutSeconds, t.Program));

  private static string Render(string title, int timeoutSeconds, string program)
  {
    int longest = LongestBacktickRun(program);
    string fence = new('`', Math.Max(3, longest + 1));
    return "---\ntitle: " + title + "\ntimeoutSeconds: " + timeoutSeconds + "\n---\n\n"
        + fence + "csharp\n" + program + "\n" + fence;
  }

  private static int LongestBacktickRun(string text)
  {
    int longest = 0;
    int current = 0;
    foreach (char ch in text)
    {
      current = ch == '`' ? current + 1 : 0;
      longest = Math.Max(longest, current);
    }

    return longest;
  }

  [Fact]
  public void Parse_RenderedTemplate_RoundTripsProgramAndFields()
  {
    GenTemplate.Sample(template =>
    {
      Result<ExecCallTemplate> parsed =
          ExecCallTemplate.Parse(Render(template.Title, template.TimeoutSeconds, template.Program));

      Assert.True(parsed.IsSuccess, parsed.Error?.Message);
      Assert.Equal(template.Title, parsed.Value.Title);
      Assert.Equal(template.TimeoutSeconds, parsed.Value.TimeoutSeconds);
      Assert.Equal(template.Program, parsed.Value.Program);
    });
  }

  [Fact]
  public void TemplateAndJsonForms_AgreeOnInputAndCallIdentity()
  {
    GenTemplate.Sample(template =>
    {
      string raw = Render(template.Title, template.TimeoutSeconds, template.Program);
      Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(raw);
      Assert.True(parsed.IsSuccess, parsed.Error?.Message);
      string json = parsed.Value.ToJson();

      Result<ExecToolInput> fromTemplate = ExecToolInput.Create(raw);
      Result<ExecToolInput> fromJson = ExecToolInput.Create(json);

      Assert.True(fromTemplate.IsSuccess, fromTemplate.Error?.Message);
      Assert.True(fromJson.IsSuccess, fromJson.Error?.Message);
      Assert.Equal(fromTemplate.Value.Title, fromJson.Value.Title);
      Assert.Equal(fromTemplate.Value.Program, fromJson.Value.Program);
      Assert.Equal(template.Program, fromJson.Value.Program);
      Assert.Equal(fromJson.Value.Program, ExecTool.CallIdentity(raw));
      Assert.Equal(ExecTool.CallIdentity(json), ExecTool.CallIdentity(raw));
    });
  }

  [Fact]
  public void Parse_ArbitraryText_NeverThrows_AndReportsTypedErrors()
  {
    Gen.OneOf(Gen.String, Gen.Const("---"), Gen.Const("```"), GenTemplateText).Sample(raw =>
    {
      Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(raw);
      Result<ExecToolInput> input = ExecToolInput.Create(raw);

      Assert.True(parsed.IsSuccess
          || (parsed.Error is not null && parsed.Error.Code.Length > 0 && parsed.Error.Message.Length > 0));
      Assert.True(input.IsSuccess || (input.Error is not null && input.Error.Code.Length > 0));
      if (parsed.IsSuccess)
      {
        Assert.InRange(parsed.Value.TimeoutSeconds, 1, ToolTimeout.MaxSeconds);
        Assert.False(string.IsNullOrWhiteSpace(parsed.Value.Title));
        Assert.True(parsed.Value.Program.Length > 0);
      }
    });
  }

  [Fact]
  public void NormalizeArguments_ArbitraryText_ReturnsInputOrCanonicalJson()
  {
    ExecTool tool = new(new StubEngine(), ExecOptions.Default, NullExecActivitySink.Instance);
    Gen.OneOf(Gen.String, GenTemplateText).Sample(raw =>
    {
      string normalized = tool.NormalizeArguments(raw);
      if (string.Equals(normalized, raw, StringComparison.Ordinal))
      {
        return;
      }

      using JsonDocument doc = JsonDocument.Parse(normalized);
      JsonElement root = doc.RootElement;
      Assert.Equal(JsonValueKind.Object, root.ValueKind);
      Assert.True(root.GetProperty("title").GetString()!.Length > 0);
      Assert.InRange(root.GetProperty("timeoutSeconds").GetInt32(), 1, ToolTimeout.MaxSeconds);
      Assert.True(root.GetProperty("program").GetString()!.Length > 0);
    });
  }

  private sealed class StubEngine : IExecEngine
  {
    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ExecParseError>>([]));

    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default)
      => Task.FromResult(ExecRunResult.Completed("ok"));
  }
}
