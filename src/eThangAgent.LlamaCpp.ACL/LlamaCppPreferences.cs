namespace eThangAgent.LlamaCpp.ACL;

/// <summary>The app-preference keys the Local models page stores its settings under.
///     <para>THEY ARE APP-WIDE, like every other provider's configuration: llama.cpp is one
///     install on this machine and one models directory, not a per-workspace choice.</para>
///     </summary>
public static class LlamaCppPreferences
{
  /// <summary>The llama-server path the user configured, when it is not on the PATH.</summary>
  public const string ServerPathKey = "llama_cpp_server_path";

  /// <summary>The directory downloaded models land in. Unset means the app's own models
  ///     directory.</summary>
  public const string ModelsDirectoryKey = "llama_cpp_models_directory";

  /// <summary>The Hugging Face access token, stored protected like the provider keys. Unset
  ///     means anonymous requests, which reach every public repository.</summary>
  public const string HuggingFaceTokenKey = "hugging_face_token";
}
