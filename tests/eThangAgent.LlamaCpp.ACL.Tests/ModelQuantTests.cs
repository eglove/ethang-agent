namespace eThangAgent.LlamaCpp.ACL.Tests;

public sealed class ModelQuantTests
{
  [Theory]
  [InlineData("Qwen2.5-7B-Instruct-Q4_K_M.gguf", "Q4_K_M")]
  [InlineData("Meta-Llama-3.1-8B-Instruct-Q8_0.gguf", "Q8_0")]
  [InlineData("gemma-2-9b-it-IQ4_XS.gguf", "IQ4_XS")]
  [InlineData("model-f16.gguf", "F16")]
  [InlineData("model-bf16.gguf", "BF16")]
  [InlineData("model.Q4_K_M.gguf", "Q4_K_M")]
  public void Of_ReadsTheQuantTheNameStates(string fileName, string expected)
      => Assert.Equal(expected, ModelQuant.Of(fileName));

  [Theory]
  [InlineData("model.gguf")]
  [InlineData("Q4_K_ML.gguf")]
  [InlineData("")]
  [InlineData(null)]
  public void Of_ReportsUnknownWhenTheNameStatesNoKnownQuant(string? fileName)
      => Assert.Equal(ModelQuant.Unknown, ModelQuant.Of(fileName));

  [Fact]
  public void Of_PrefersTheLongerLabelWhenOneContainsAnother()
      => Assert.Equal("Q4_K_M", ModelQuant.Of("repo-Q4_K_M.gguf"));
}
