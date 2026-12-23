namespace eThangAgent.LlamaCpp.ACL;

/// <summary>One Hugging Face repository that publishes GGUF files.</summary>
/// <param name="Id">The repository id, as 'owner/name'.</param>
/// <param name="Downloads">The download count Hugging Face reports, or zero when it states none.</param>
/// <param name="Likes">The like count Hugging Face reports, or zero when it states none.</param>
public sealed record ModelRepo(string Id, int Downloads, int Likes);
