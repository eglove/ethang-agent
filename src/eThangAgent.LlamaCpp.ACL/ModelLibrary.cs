using eThangAgent.SharedKernel;

namespace eThangAgent.LlamaCpp.ACL;

/// <summary>The GGUF files present in the models directory.
///     <para>THE DIRECTORY IS THE LIBRARY. A model is installed when its file is there and
///     complete, so the list is read from the disk each time rather than from a record that
///     could disagree with it; a file deleted in Explorer disappears from the list, and a
///     partial download is not a model.</para></summary>
public static class ModelLibrary
{
  /// <summary>The models directory used when the user has not named one: the app's own local
  ///     data directory.</summary>
  public static string DefaultDirectory =>
      Path.Combine(
          Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
          "eThangAgent",
          "models");

  /// <summary>The installed models, in name order. A directory that does not exist yet is an
  ///     empty library rather than a failure: no download has run.</summary>
  /// <param name="modelsDirectory">The directory to read.</param>
  public static Result<IReadOnlyList<InstalledModel>> List(string modelsDirectory)
  {
    if (string.IsNullOrWhiteSpace(modelsDirectory))
    {
      return Result.Failure<IReadOnlyList<InstalledModel>>(new DomainError("InvalidModelsDirectory",
          "no models directory is configured."));
    }

    if (!Directory.Exists(modelsDirectory))
    {
      return Result.Success<IReadOnlyList<InstalledModel>>([]);
    }

    List<InstalledModel> models = [];
    foreach (string path in Directory.EnumerateFiles(modelsDirectory, "*.gguf"))
    {
      FileInfo info = new(path);
      models.Add(new InstalledModel(info.Name, info.FullName, info.Length, ModelQuant.Of(info.Name)));
    }

    return Result.Success<IReadOnlyList<InstalledModel>>(
        [.. models.OrderBy(model => model.FileName, StringComparer.OrdinalIgnoreCase)]);
  }
}
