namespace eThangAgent.Desktop;

/// <summary>The Local models page's stored settings, read once at startup: the llama-server path,
///     the models directory and the Hugging Face access token, each null when unset.</summary>
/// <param name="ServerPath">The configured llama-server path, or null to search PATH.</param>
/// <param name="ModelsDirectory">The models directory, or null for the app's default.</param>
/// <param name="HuggingFaceToken">The Hugging Face access token, or null for anonymous
///     requests.</param>
internal sealed record LocalModelPreferences(string? ServerPath, string? ModelsDirectory,
    string? HuggingFaceToken)
{
  /// <summary>Nothing configured: the page opens on its defaults.</summary>
  public static LocalModelPreferences Empty { get; } = new(null, null, null);
}
