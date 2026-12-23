using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.LlamaCpp.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Desktop;

/// <summary>The normalized secrets a settings save wrote, so the caller applies exactly what
///     landed rather than re-reading the store. A null member means the field was blank, which
///     is how a cleared credential is expressed.</summary>
/// <param name="OpenRouterKey">The OpenRouter API key.</param>
/// <param name="ManagementKey">The optional OpenRouter management key.</param>
/// <param name="CloudflareAccountId">The Cloudflare account id.</param>
/// <param name="CloudflareApiToken">The Cloudflare API token.</param>
/// <param name="CloudflareGatewayId">The optional Cloudflare AI Gateway id.</param>
/// <param name="LocalServerBaseUrl">The local model server's address, or null for the
///     default.</param>
internal sealed record PersistedSettings(string? OpenRouterKey, string? ManagementKey,
    string? CloudflareAccountId, string? CloudflareApiToken, string? CloudflareGatewayId = null,
    string? LocalServerBaseUrl = null);

/// <summary>Writes a confirmed <see cref="SettingsUpdate"/> to the app preference store.
///     <para>ONE WRITER, TWO CALLERS. The main window's shell and the launcher's Settings entry
///     are the same dialog over the same store, so a save from either lands through this one
///     implementation - a second copy would be a second answer waiting to disagree about which
///     key holds what.</para>
///     <para>Every write is best effort: a store failure is logged to stderr and never fails the
///     save, so the worst case is a setting that did not land rather than a lost window.</para>
///     <para>Plaintext keys never reach durable storage: without a protector a key save is
///     skipped with a note instead of stored raw.</para></summary>
/// <param name="preferences">The app preference store, or null for a host that remembers nothing.</param>
/// <param name="keyProtector">Protects keys before they reach durable storage.</param>
internal sealed class SettingsPersistence(IAppPreferenceStore? preferences, IApiKeyProtector? keyProtector)
{
  private readonly IAppPreferenceStore? _preferences = preferences;
  private readonly IApiKeyProtector? _keyProtector = keyProtector;

  /// <summary>Persists every field of the update: the four secrets (protected) and every
  ///     plaintext knob, the global file lists included. Returns the normalized values the caller
  ///     applies to its live settings, so one normalization serves both the write and the
  ///     rebind.</summary>
  /// <param name="update">The confirmed update.</param>
  /// <param name="preferredProviderId">The provider the scoped settings belong to.</param>
  public async Task<PersistedSettings> ApplyAsync(SettingsUpdate update, string preferredProviderId)
  {
    ArgumentNullException.ThrowIfNull(update);
    ArgumentException.ThrowIfNullOrWhiteSpace(preferredProviderId);
    PersistedSettings persisted = new(
        Normalize(update.OpenRouterApiKey),
        Normalize(update.OpenRouterManagementKey),
        Normalize(update.CloudflareAccountId),
        Normalize(update.CloudflareApiToken),
        Normalize(update.CloudflareGatewayId),
        Normalize(update.LocalServerBaseUrl));

    await PersistTextAsync(update, persisted).ConfigureAwait(false);
    PersistScoped(update, preferredProviderId);
    return persisted;
  }

  /// <summary>Writes the local server's address preference, or deletes it when the address is
  ///     null. The harness's own llama.cpp server calls this when it starts and stops, so the
  ///     vendor follows the server without a settings save.</summary>
  /// <param name="preferences">The app preference store, or null for a host that remembers
  ///     nothing.</param>
  /// <param name="address">The address the server answers on, or null when it stopped.</param>
  public static Task PersistLocalServerAddressAsync(IAppPreferenceStore? preferences, string? address)
      => new SettingsPersistence(preferences, null)
          .PersistPreferenceAsync(LocalServerSettings.BaseUrlPreferenceKey, Normalize(address));

  /// <summary>Trims a field and reads a blank as 'cleared'.</summary>
  /// <param name="value">The field's text.</param>
  public static string? Normalize(string? value)
  {
    string trimmed = value?.Trim() ?? string.Empty;
    return trimmed.Length == 0 ? null : trimmed;
  }

  /// <summary>Writes one file list under its preference key: an empty list deletes the key, so
  ///     an unconfigured scope leaves nothing behind for the session factory to read.</summary>
  /// <param name="preferences">The store, or null when nothing is remembered.</param>
  /// <param name="preferenceKey">The key the list lives under.</param>
  /// <param name="entries">The rows to write.</param>
  /// <param name="serialize">The list's own serialization.</param>
  public static async Task PersistFileListAsync(IAppPreferenceStore? preferences,
      string preferenceKey, IReadOnlyList<SessionFileEntry> entries,
      Func<IReadOnlyList<SessionFileEntry>, string> serialize)
  {
    ArgumentNullException.ThrowIfNull(serialize);
    ArgumentNullException.ThrowIfNull(entries);
    if (preferences is null)
    {
      return; // test seam: nothing is remembered
    }

    // Named decision (CA1031): preference persistence must not take the window down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      bool landed = entries.Count == 0
          ? await preferences.DeleteAsync(preferenceKey).ConfigureAwait(false)
          : await preferences.SetAsync(preferenceKey, serialize(entries)).ConfigureAwait(false);
      if (!landed)
      {
        await Console.Error.WriteLineAsync($"preference write failed for '{preferenceKey}'").ConfigureAwait(false);
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(
          $"preference write failed for '{preferenceKey}': {ex.Message}").ConfigureAwait(false);
    }
#pragma warning restore CA1031
  }

  /// <summary>Persists every non-scoped field of the update.</summary>
  private async Task PersistTextAsync(SettingsUpdate update, PersistedSettings persisted)
  {
    await PersistApiKeyAsync(OpenRouterSettings.PreferenceKey, persisted.OpenRouterKey)
        .ConfigureAwait(false);
    await PersistApiKeyAsync(OpenRouterSettings.ManagementKeyPreferenceKey, persisted.ManagementKey)
        .ConfigureAwait(false);
    // The Cloudflare credential is a secret on the same terms as the OpenRouter key: stored
    // protected, cleared by a blank field, and app-wide rather than per workspace.
    await PersistApiKeyAsync(CloudflareSettings.AccountIdPreferenceKey, persisted.CloudflareAccountId)
        .ConfigureAwait(false);
    await PersistApiKeyAsync(CloudflareSettings.ApiTokenPreferenceKey, persisted.CloudflareApiToken)
        .ConfigureAwait(false);
    // The gateway id is not a secret: it is an ordinary preference, cleared by a blank field on
    // the same terms as the base URL beside it.
    await PersistPreferenceAsync(CloudflareSettings.GatewayIdPreferenceKey, persisted.CloudflareGatewayId)
        .ConfigureAwait(false);
    // The local server's address is not a secret either: an ordinary preference, cleared by a
    // blank field, which then means the default address rather than no vendor.
    await PersistPreferenceAsync(LocalServerSettings.BaseUrlPreferenceKey, persisted.LocalServerBaseUrl)
        .ConfigureAwait(false);
    // The Local models page's settings: the server path and the models directory are not
    // secrets, and the Hugging Face token is protected like every other credential.
    await PersistPreferenceAsync(LlamaCppPreferences.ServerPathKey,
        Normalize(update.LlamaCppServerPath)).ConfigureAwait(false);
    await PersistPreferenceAsync(LlamaCppPreferences.ModelsDirectoryKey,
        Normalize(update.LlamaCppModelsDirectory)).ConfigureAwait(false);
    await PersistApiKeyAsync(LlamaCppPreferences.HuggingFaceTokenKey,
        Normalize(update.HuggingFaceToken)).ConfigureAwait(false);
    await PersistPreferenceAsync(AppPreferenceCommitStyleProvider.PreferenceKey,
        update.CommitStyle.ToString()).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.MaxConcurrentAgents,
        Normalize(update.MaxConcurrentAgentsText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.DefaultModel,
        Normalize(update.DefaultModelText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.WatchdogTickInterval,
        Normalize(update.WatchdogTickText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.WatchdogIdleThreshold,
        Normalize(update.WatchdogIdleText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.WatchdogMaxWrapUpAttempts,
        Normalize(update.WatchdogWrapUpText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.RootTurnIdle,
        Normalize(update.RootTurnIdleText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.OpenRouterBaseUrl,
        Normalize(update.OpenRouterBaseUrlText)).ConfigureAwait(false);
    await PersistPreferenceAsync(AgentPreferenceKeys.ComputerUseEnabled,
        update.ComputerUse ? "true" : "false").ConfigureAwait(false);
    // Retention window (issue #246): '0' is stored as the zero-hour window, which the sweep reads
    // as 'delete nothing'; blank deletes the key so the thirty-day default applies.
    await PersistPreferenceAsync(RetentionSweep.WindowHoursKey,
        Normalize(update.RetentionWindowText)).ConfigureAwait(false);
    // The ticked tools (plan #209) are one global preference like the rest: null is an empty
    // selection, which the store expresses as a delete rather than as a written blank.
    await PersistPreferenceAsync(PathToolPreferences.Key,
        Normalize(update.PathToolsText)).ConfigureAwait(false);
    // The two lists that apply to EVERY workspace: an empty list deletes its key.
    await PersistFileListAsync(_preferences, SessionFilePreferences.GlobalKey,
        update.GlobalSessionFiles ?? [], SessionFilePreferences.Serialize).ConfigureAwait(false);
    await PersistFileListAsync(_preferences, SkillDirectoryPreferences.GlobalKey,
        update.GlobalSkillDirectories ?? [], SkillDirectoryPreferences.Serialize).ConfigureAwait(false);
    await PersistFileListAsync(_preferences, WorkflowDirectoryPreferences.GlobalKey,
        update.GlobalWorkflowDirectories ?? [], WorkflowDirectoryPreferences.Serialize).ConfigureAwait(false);
  }

  /// <summary>Persists the scoped setting of an update: the skill-registry default target.
  ///     Absent values delete their key.</summary>
  private void PersistScoped(SettingsUpdate update, string preferredProviderId)
  {
    ArgumentNullException.ThrowIfNull(preferredProviderId);
    // Skill-registry default target (plan #29 T12): absent text deletes the key (unset),
    // 'global'/'workspace' store verbatim; the loader strict-parses on read.
    if (update.SkillRegistryDefaultTarget is { } registryTarget)
    {
      _ = registryTarget.Length == 0
          ? _preferences?.DeleteAsync(AgentPreferenceKeys.SkillRegistryDefaultTarget)
          : _preferences?.SetAsync(AgentPreferenceKeys.SkillRegistryDefaultTarget, registryTarget);
    }
  }

  /// <summary>Writes one key preference: set (protected) when configured, delete when cleared.
  ///     A configured key with no protector is skipped with a note rather than stored raw.</summary>
  private async Task PersistApiKeyAsync(string preferenceKey, string? apiKey)
  {
    if (_preferences is null)
    {
      return; // test seam: nothing is remembered
    }

    if (apiKey is not null && _keyProtector is null)
    {
      await Console.Error.WriteLineAsync(
          $"no API key protector configured; '{preferenceKey}' not persisted").ConfigureAwait(false);
      return;
    }

    // Named decision (CA1031): preference persistence must not take the window down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      bool landed = apiKey is null
          ? await _preferences.DeleteAsync(preferenceKey).ConfigureAwait(false)
          : await _preferences.SetAsync(preferenceKey, _keyProtector!.Protect(apiKey)).ConfigureAwait(false);
      if (!landed)
      {
        await Console.Error.WriteLineAsync(
            $"api key preference write failed for '{preferenceKey}'").ConfigureAwait(false);
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(
          $"api key preference write failed for '{preferenceKey}': {ex.Message}").ConfigureAwait(false);
    }
#pragma warning restore CA1031
  }

  /// <summary>Writes one plaintext preference (never a secret). A null value deletes the
  ///     preference, which is how a blank field clears it.</summary>
  private async Task PersistPreferenceAsync(string preferenceKey, string? value)
  {
    if (_preferences is null)
    {
      return; // test seam: nothing is remembered
    }

    // Named decision (CA1031): preference persistence must not take the window down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      bool landed = value is null
          ? await _preferences.DeleteAsync(preferenceKey).ConfigureAwait(false)
          : await _preferences.SetAsync(preferenceKey, value).ConfigureAwait(false);
      if (!landed)
      {
        await Console.Error.WriteLineAsync(
            $"preference write failed for '{preferenceKey}'").ConfigureAwait(false);
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(
          $"preference write failed for '{preferenceKey}': {ex.Message}").ConfigureAwait(false);
    }
#pragma warning restore CA1031
  }
}
