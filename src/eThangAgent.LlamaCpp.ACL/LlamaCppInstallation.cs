namespace eThangAgent.LlamaCpp.ACL;

/// <summary>Where llama.cpp's server executable was found on this machine.</summary>
/// <param name="ServerPath">The absolute path of the llama-server executable.</param>
public sealed record LlamaCppInstallation(string ServerPath);
