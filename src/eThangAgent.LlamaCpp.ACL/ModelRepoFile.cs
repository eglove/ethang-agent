namespace eThangAgent.LlamaCpp.ACL;

/// <summary>One downloadable GGUF file inside a Hugging Face repository.</summary>
/// <param name="RepoId">The repository the file belongs to, as 'owner/name'.</param>
/// <param name="FileName">The file's path inside the repository.</param>
/// <param name="SizeBytes">The file's size in bytes, or zero when the repository states none.</param>
/// <param name="Quant">The quantization the file name states, or 'unknown' when it states none.</param>
public sealed record ModelRepoFile(string RepoId, string FileName, long SizeBytes, string Quant);
