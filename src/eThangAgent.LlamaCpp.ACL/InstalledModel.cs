namespace eThangAgent.LlamaCpp.ACL;

/// <summary>One GGUF file present in the models directory.</summary>
/// <param name="FileName">The file's name, extension included.</param>
/// <param name="FullPath">The absolute path of the file.</param>
/// <param name="SizeBytes">The file's size in bytes.</param>
/// <param name="Quant">The quantization the file name states, or 'unknown' when it states none.</param>
public sealed record InstalledModel(string FileName, string FullPath, long SizeBytes, string Quant)
{
  /// <summary>The name a server and a picker show: the file name without its extension.</summary>
  public string DisplayName => Path.GetFileNameWithoutExtension(FileName);
}
