using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop;

/// <summary>Builds the Local models settings page over the process's llama.cpp host.
///     <para>THE PAGE IS BUILT PER OPEN so its detection reflects this machine now, while the
///     server host it drives is the process's one instance: a server started from the dialog
///     keeps running after the dialog closes.</para></summary>
internal static class LocalModelsPageFactory
{
  /// <summary>The page builder for one settings open, or null when the host wired no llama.cpp
  ///     runtime or no way to apply the address a server answers on.</summary>
  /// <param name="host">The process's llama.cpp runtime, or null when none was wired.</param>
  /// <param name="applyAddress">Applies a local server address the harness's own llama.cpp
  ///     server started or stopped, or null when the host offers no such action.</param>
  public static Func<LocalModelsViewModel>? Create(LocalModelsHost? host,
      Func<string?, Task>? applyAddress)
      => host is null || applyAddress is null
          ? null
          : () => new LocalModelsViewModel(host, applyAddress);
}
