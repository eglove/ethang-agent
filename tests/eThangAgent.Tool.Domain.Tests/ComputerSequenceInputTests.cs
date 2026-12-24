using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The sequence action's parser contract: steps parse through the same strict
///     parser a single call uses, an empty list is refused, and a nested sequence is refused.
///     </summary>
public class ComputerSequenceInputTests
{
  private static string WithTimeout(string inner) =>
      "{" + "\"timeoutSeconds\":120" + (inner.Length == 0 ? "" : "," + inner) + "}";

  private const string TwoSteps =
      "\"action\":\"sequence\",\"steps\":[" +
      "{\"action\":\"click\",\"app_ref\":{\"pid\":42},\"target\":{\"type\":\"element\",\"index\":3}}," +
      "{\"action\":\"type\",\"text\":\"hello\"}]";

  private const string EmptySteps = "\"action\":\"sequence\",\"steps\":[]";

  private const string NestedSteps =
      "\"action\":\"sequence\",\"steps\":[" +
      "{\"action\":\"sequence\",\"steps\":[{\"action\":\"type\",\"text\":\"x\"}]}]";

  [Fact]
  public void Sequence_ParsesSteps()
  {
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(WithTimeout(TwoSteps));
    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    ComputerCommand.Sequence command = Assert.IsType<ComputerCommand.Sequence>(parsed.Value.ToCommand());
    Assert.Equal(2, command.Steps.Count);
    _ = Assert.IsType<ComputerCommand.Click>(command.Steps[0]);
    _ = Assert.IsType<ComputerCommand.TypeText>(command.Steps[1]);
  }

  [Fact]
  public void Sequence_EmptySteps_Fails()
  {
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(WithTimeout(EmptySteps));
    Assert.False(parsed.IsSuccess);
  }

  [Fact]
  public void Sequence_NestedSequence_Fails()
  {
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(WithTimeout(NestedSteps));
    Assert.False(parsed.IsSuccess);
  }
}
