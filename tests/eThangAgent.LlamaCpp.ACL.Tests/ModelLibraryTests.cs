using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.LlamaCpp.ACL.Tests;

public sealed class ModelLibraryTests
{
  [Fact]
  public void List_ReturnsTheGgufFilesWithSizeAndQuant()
  {
    DirectoryInfo directory = TestTempRoot.CreateDirectory("models");
    File.WriteAllBytes(Path.Combine(directory.FullName, "tiny-Q4_K_M.gguf"), new byte[16]);

    Result<IReadOnlyList<InstalledModel>> listed = ModelLibrary.List(directory.FullName);

    Assert.True(listed.IsSuccess);
    InstalledModel model = Assert.Single(listed.Value);
    Assert.Equal("tiny-Q4_K_M.gguf", model.FileName);
    Assert.Equal("tiny-Q4_K_M", model.DisplayName);
    Assert.Equal(16, model.SizeBytes);
    Assert.Equal("Q4_K_M", model.Quant);
  }

  [Fact]
  public void List_IgnoresAPartialDownload()
  {
    DirectoryInfo directory = TestTempRoot.CreateDirectory("models");
    File.WriteAllBytes(Path.Combine(directory.FullName, "half-Q4_K_M.gguf.part"), new byte[4]);

    Result<IReadOnlyList<InstalledModel>> listed = ModelLibrary.List(directory.FullName);

    Assert.True(listed.IsSuccess);
    Assert.Empty(listed.Value);
  }

  [Fact]
  public void List_IsEmptyWhenTheDirectoryDoesNotExistYet()
  {
    string missing = Path.Combine(TestTempRoot.Root, "no-such-models-" + Guid.NewGuid().ToString("N"));

    Result<IReadOnlyList<InstalledModel>> listed = ModelLibrary.List(missing);

    Assert.True(listed.IsSuccess);
    Assert.Empty(listed.Value);
  }

  [Fact]
  public void List_RefusesABlankDirectory()
  {
    Result<IReadOnlyList<InstalledModel>> listed = ModelLibrary.List("  ");

    Assert.False(listed.IsSuccess);
    Assert.Equal("InvalidModelsDirectory", listed.Error.Code);
  }
}
