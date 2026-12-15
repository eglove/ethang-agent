using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain.Mcp;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One row of the MCP servers dialog's list: the config row's fields plus
///     the pooled access's live state (issue #106). Display fields only - the form
///     edits a snapshot, the store persists it.</summary>
internal sealed record McpServerRow(
    int Id,
    string Name,
    McpApprovalState Approval,
    McpTransport Transport,
    string CommandOrUrl,
    McpConnectionState State,
    string? Error,
    string? Stderr)
{
  public string StateDisplay => State switch
  {
    McpConnectionState.NotConnected => "not connected",
    McpConnectionState.Connected => "connected",
    McpConnectionState.Failed => "failed",
    _ => "unknown",
  };

  public string ApprovalDisplay => Approval switch
  {
    McpApprovalState.Pending => "pending",
    McpApprovalState.Approved => "approved",
    McpApprovalState.Revoked => "revoked",
    _ => "unknown",
  };

  public string TransportDisplay => Transport == McpTransport.Stdio ? "stdio" : "http";

  public string Detail => $"{TransportDisplay} - {CommandOrUrl} - {StateDisplay}";
}

/// <summary>View-model behind the MCP servers dialog (issue #106): the configured
///     servers' list with live status (from the session's SHARED pooled access), a
///     JSON config form writing through the V15 store, the approval controls (the
///     trust event: approve, revoke), and removal (tokens deleted with the row).
///     Editing a server's launch re-opens approval - the trust decision was about
///     THAT launch, and the row must not stay approved over a changed one. Pure
///     state and commands; window mechanics belong to the view. Guards fail with
///     structured error text, never exceptions. The status refresh reads the
///     access's listing, which never connects anything. No status updates are pushed
///     (the pool is lazy); the dialog refreshes on open and on demand.</summary>
internal sealed partial class McpServersViewModel : ObservableObject
{
  private readonly IMcpServerStore _store;
  private readonly IMcpServerAccess _access;
  private readonly string _workspaceId;

  public IRelayCommand SaveCommand { get; }

  public IRelayCommand RemoveCommand { get; }

  public IRelayCommand ApproveCommand { get; }

  public IRelayCommand RevokeCommand { get; }

  public IRelayCommand RefreshCommand { get; }

  [ObservableProperty]
  public partial bool IsLoading { get; set; }

  [ObservableProperty]
  public partial string? LoadError { get; set; }

  [ObservableProperty]
  public partial IReadOnlyList<McpServerRow> Servers { get; set; } = [];

  [ObservableProperty]
  [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
  [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
  [NotifyCanExecuteChangedFor(nameof(RevokeCommand))]
  public partial McpServerRow? Selected { get; set; }

  // ---- form state (a JSON config snapshot of the selected row, or a blank add) ----

  /// <summary>The row being edited, or null when the form adds a new server.</summary>
  public McpServerRow? Editing { get; private set; }

  /// <summary>The config text: the mcp tool's add input, or a single-server
  ///     mcpServers snippet. Validated live; <see cref="FormErrorText"/> names the
  ///     first problem.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(FormErrorText))]
  [NotifyPropertyChangedFor(nameof(FormMessage))]
  [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
  public partial string FormJson { get; set; } = string.Empty;

  /// <summary>Why the last save failed, or null. A store fault lands here.</summary>
  [ObservableProperty]
  public partial string? FormError { get; set; }

  [ObservableProperty]
  public partial string? ActionError { get; set; }

  /// <summary>The selected server's recent trust/gate decisions (issue #107): the
  ///     readable side of the decision log - one line per decision, oldest first.</summary>
  [ObservableProperty]
  public partial IReadOnlyList<string> SelectedDecisions { get; set; } = [];

  [ObservableProperty]
  public partial bool IsFormOpen { get; private set; }

  /// <summary>The form's live validation problem, or null when the config is usable.</summary>
  public string? FormErrorText => FormProblem();

  /// <summary>The message the form shows: a save failure first, else the live validation
  ///     problem.</summary>
  public string? FormMessage => FormError ?? FormErrorText;

  /// <summary>Re-raises the shown message when a save failure lands or clears.</summary>
  /// <param name="value">The error just assigned.</param>
  partial void OnFormErrorChanged(string? value) => OnPropertyChanged(nameof(FormMessage));

  // JSON002 fires only in the format/IDE host; the pragma pair is the repo's named
  // decision for hand-written JSON shapes.
#pragma warning disable JSON002 // Probable JSON string detected
  private const string AddTemplate = "{\n  \"server\": \"\",\n  \"command\": \"\"\n}";
#pragma warning restore JSON002 // Probable JSON string detected

  private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

  public McpServersViewModel(IMcpServerStore store, IMcpServerAccess access, string workspaceId)
  {
    _store = store ?? throw new ArgumentNullException(nameof(store));
    _access = access ?? throw new ArgumentNullException(nameof(access));
    _workspaceId = string.IsNullOrWhiteSpace(workspaceId)
        ? throw new ArgumentException("Workspace id must be non-empty.", nameof(workspaceId))
        : workspaceId;

    // Commands exist before the observable properties: setting those raises the
    // changed hooks, which requery command availability. Guards in the actions are
    // load-bearing: ICommand.Execute does not consult CanExecute.
    SaveCommand = new RelayCommand(Save, () => IsFormOpen && FormErrorText is null);
    RemoveCommand = new RelayCommand(Remove, () => Selected is not null);
    ApproveCommand = new RelayCommand(() => SetApproval(McpApprovalState.Approved), () => Selected is not null);
    RevokeCommand = new RelayCommand(() => SetApproval(McpApprovalState.Revoked), () => Selected is not null);
    RefreshCommand = new RelayCommand(() => _ = LoadAsync());
  }

  /// <summary>Fetches the configured rows and the pooled access's live listing
  ///     (never connects) off the UI thread and fills the list. A failure lands in
  ///     <see cref="LoadError"/>; the dialog stays open.</summary>
  public async Task LoadAsync()
  {
    if (IsLoading)
    {
      return;
    }

    IsLoading = true;
    // Named decision (CA1031): a loader fault must land in the dialog's error state,
    // never escape - the fire-and-forget refresh cannot observe it.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Task<Result<IReadOnlyList<McpServerConfig>>> storeTask = Task.Run(
          () => _store.ListAsync(_workspaceId, CancellationToken.None));
      Task<McpOutcome> statusTask = Task.Run(
          () => _access.ExecuteAsync(new McpCommand.ListServers(), CancellationToken.None));
      Result<IReadOnlyList<McpServerConfig>> configs = await storeTask.ConfigureAwait(true);
      if (!configs.IsSuccess)
      {
        LoadError = configs.Error.Message;
        return;
      }

      McpOutcome outcome = await statusTask.ConfigureAwait(true);
      Dictionary<string, McpServerStatus> live = outcome is McpOutcome.Status status
          ? status.Servers.ToDictionary(s => s.Name, StringComparer.Ordinal)
          : [];

      Servers = [.. configs.Value.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c =>
      {
        McpServerStatus statusRow = live.GetValueOrDefault(c.Name,
            new McpServerStatus(c.Name, c.ApprovalState, c.Transport, c.CommandOrUrl,
                McpConnectionState.NotConnected, [], null, null));
        return new McpServerRow(c.Id, c.Name, c.ApprovalState, c.Transport, c.CommandOrUrl,
            statusRow.State, statusRow.Error, statusRow.Stderr);
      })];
      SelectedDecisions = await LoadDecisionsAsync().ConfigureAwait(true);
      LoadError = null;
    }
    catch (Exception ex)
    {
      LoadError = ex.Message;
    }
    finally
    {
      IsLoading = false;
    }
#pragma warning restore CA1031
  }

  /// <summary>Opens the form blank for a new server, its config text carrying the two
  ///     required keys.</summary>
  public void BeginAdd()
  {
    Editing = null;
    IsFormOpen = true;
    FormJson = AddTemplate;
    FormError = null;
    ActionError = null;
  }

  /// <summary>Closes the form without saving (the Cancel button).</summary>
  public void CloseForm()
  {
    IsFormOpen = false;
    Editing = null;
    FormError = null;
  }

  /// <summary>Opens the form prefilled with the selected row's stored config as JSON. The
  ///     pinned version and the gate prefill from the store too: a blanked pin would read
  ///     as a version CHANGE and spuriously re-open approval.</summary>
  public void BeginEdit(McpServerRow row)
  {
    Editing = row;
    IsFormOpen = true;
    FormJson = RenderConfig(LoadStored(row.Id), row);
    FormError = null;
    ActionError = null;
  }

  /// <summary>The stored row rendered as the form's config text. A missing row (store
  ///     fault) renders the list row's own launch fields so the form still opens.</summary>
  private static string RenderConfig(McpServerConfig? stored, McpServerRow row)
  {
    JsonObject config = stored is null ? RenderRow(row) : RenderStored(stored);
    return config.ToJsonString(Indented);
  }

  /// <summary>The stored row's launch fields as a config object, its pin and gate included.</summary>
  private static JsonObject RenderStored(McpServerConfig stored)
  {
    JsonObject config = new()
    {
      ["server"] = stored.Name,
      ["transport"] = TransportName(stored.Transport),
      ["command"] = stored.CommandOrUrl,
      ["args"] = ParseOr(stored.ArgsJson, "[]"),
      ["env"] = ParseOr(stored.EnvJson, "{}"),
      ["headers"] = ParseOr(stored.HeadersJson, "{}"),
      ["gate"] = GateName(stored.GateMode),
    };

    if (!string.IsNullOrEmpty(stored.PinnedVersion))
    {
      config["pinnedVersion"] = stored.PinnedVersion;
    }

    return config;
  }

  /// <summary>The list row's own launch fields as a config object, for a store read that
  ///     failed.</summary>
  private static JsonObject RenderRow(McpServerRow row) => new()
  {
    ["server"] = row.Name,
    ["transport"] = TransportName(row.Transport),
    ["command"] = row.CommandOrUrl,
    ["args"] = ParseOr(null, "[]"),
    ["env"] = ParseOr(null, "{}"),
    ["headers"] = ParseOr(null, "{}"),
    ["gate"] = GateName(McpGateMode.None),
  };

  /// <summary>The config text's spelling of a transport.</summary>
  private static string TransportName(McpTransport transport) =>
      transport == McpTransport.Http ? "http" : "stdio";

  /// <summary>The config text's spelling of a gate mode.</summary>
  private static string GateName(McpGateMode gate) =>
      gate == McpGateMode.Mutating ? "mutating" : "none";

  /// <summary>A stored JSON column as a node, or the fallback shape when the column is
  ///     blank or unreadable.</summary>
  private static JsonNode ParseOr(string? json, string fallback)
  {
    string text = string.IsNullOrWhiteSpace(json) ? fallback : json;
    try
    {
      return JsonNode.Parse(text) ?? JsonNode.Parse(fallback)!;
    }
    catch (JsonException)
    {
      return JsonNode.Parse(fallback)!;
    }
  }

  /// <summary>The stored row for one id - the form prefills from the store, not the
  ///     list row record (which carries none of the JSON fields).</summary>
  private McpServerConfig? LoadStored(int id)
  {
    // Named decision (CA1031): a store fault degrades to null - the form still
    // opens, the user can re-enter the JSON.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<McpServerConfig> row = _store.GetAsync(id, _workspaceId).GetAwaiter().GetResult();
      return row.IsSuccess ? row.Value : null;
    }
    catch (Exception)
    {
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>The form's validation problem, or null when the config parses to a usable
  ///     server spec.</summary>
  private string? FormProblem()
  {
    Result<McpServerSpec> spec = ParseSpec();
    return spec.IsSuccess ? null : spec.Error.Message;
  }

  /// <summary>Parses the config text into a server spec through the mcp tool's own add
  ///     contract: the flat input, or the single server a standard mcpServers snippet
  ///     names. The add action and the workspace scope are filled in when omitted; a
  ///     foreign action, an unknown key, and a scope on an edit are refused.</summary>
  private Result<McpServerSpec> ParseSpec()
  {
    Result<JsonObject> root = ParseRoot();
    if (!root.IsSuccess)
    {
      return Result.Failure<McpServerSpec>(root.Error);
    }

    Result<JsonObject> flattened = Flatten(root.Value);
    if (!flattened.IsSuccess)
    {
      return Result.Failure<McpServerSpec>(flattened.Error);
    }

    JsonObject flat = flattened.Value;
    string? problem = NormalizeAction(flat) ?? NormalizeScope(flat);
    return problem is not null
        ? Refuse(problem)
        : ToSpec(flat);
  }

  /// <summary>The config text as a JSON object, or the reason it is not one.</summary>
  private Result<JsonObject> ParseRoot()
  {
    if (string.IsNullOrWhiteSpace(FormJson))
    {
      return RefuseObject("The config must be a JSON object.");
    }

    JsonNode? node;
    try
    {
      node = JsonNode.Parse(FormJson);
    }
    catch (JsonException ex)
    {
      return RefuseObject($"The config is not valid JSON: {ex.Message}");
    }

    return node is JsonObject root
        ? Result.Success(root)
        : RefuseObject("The config must be a JSON object.");
  }

  /// <summary>The flat input parsed into a server spec through the mcp tool's own add
  ///     contract.</summary>
  private static Result<McpServerSpec> ToSpec(JsonObject flat)
  {
    Result<McpToolInput> parsed = McpToolInput.Create(flat.ToJsonString());
    return parsed.IsSuccess
        ? SpecOf(parsed.Value)
        : Result.Failure<McpServerSpec>(parsed.Error);
  }

  /// <summary>The spec the parsed input carries.</summary>
  private static Result<McpServerSpec> SpecOf(McpToolInput input) =>
      input.Spec is { } spec
          ? Result.Success(spec)
          : Refuse("The config names no server to add.");

  /// <summary>The flat add input: the config itself, or the one server an mcpServers
  ///     snippet names.</summary>
  private static Result<JsonObject> Flatten(JsonObject root)
  {
    if (!root.ContainsKey("mcpServers"))
    {
      return Result.Success((JsonObject)root.DeepClone());
    }

    if (root.Count != 1)
    {
      return RefuseObject("Give either mcpServers or a flat config, not both.");
    }

    if (root["mcpServers"] is not JsonObject servers)
    {
      return RefuseObject("mcpServers must be an object of server name to server config.");
    }

    if (servers.Count != 1)
    {
      return RefuseObject($"Add one server at a time: mcpServers holds {servers.Count} servers.");
    }

    KeyValuePair<string, JsonNode?> entry = servers.GetAt(0);
    return entry.Value is JsonObject body
        ? FlattenEntry(entry.Key, body)
        : RefuseObject($"The config for '{entry.Key}' must be a JSON object.");
  }

  /// <summary>One mcpServers entry as the flat input: the entry's name becomes the server,
  ///     and the snippet's own spellings - type for the transport, url for the endpoint -
  ///     map onto the flat keys.</summary>
  private static Result<JsonObject> FlattenEntry(string name, JsonObject body)
  {
    if (body.ContainsKey("server"))
    {
      return RefuseObject($"'{name}' is the server name in mcpServers: remove 'server' from its config.");
    }

    JsonObject flat = new() { ["server"] = name };
    foreach (KeyValuePair<string, JsonNode?> property in body)
    {
      string key = Alias(property.Key);
      if (flat.ContainsKey(key))
      {
        return RefuseObject($"'{property.Key}' sets '{key}', which the config already gives: give one.");
      }

      flat[key] = property.Value?.DeepClone();
    }

    if (body.ContainsKey("url") && !flat.ContainsKey("transport"))
    {
      flat["transport"] = "http";
    }

    return Result.Success(flat);
  }

  /// <summary>A snippet key's flat spelling: 'type' is the transport, 'url' the endpoint.</summary>
  private static string Alias(string key) => key switch
  {
    "type" => "transport",
    "url" => "command",
    _ => key,
  };

  /// <summary>Fills in the implied add action and refuses any other one.</summary>
  private static string? NormalizeAction(JsonObject flat)
  {
    if (!flat.TryGetPropertyValue("action", out JsonNode? given))
    {
      flat["action"] = "add";
      return null;
    }

    bool isAdd = given is JsonValue value && value.TryGetValue(out string? text)
        && string.Equals(text, "add", StringComparison.Ordinal);
    return isAdd ? null : "This form adds one server: leave out 'action' or set it to \"add\".";
  }

  /// <summary>Fills in the dialog's default scope (this workspace) on an add, and refuses a
  ///     scope on an edit, where the row keeps the scope it was added with.</summary>
  private string? NormalizeScope(JsonObject flat)
  {
    bool given = flat.ContainsKey("scope");
    if (Editing is not null)
    {
      return given ? "A server's scope is chosen when it is added: remove 'scope' to edit it." : null;
    }

    if (!given)
    {
      flat["scope"] = "workspace";
    }

    return null;
  }

  private static Result<McpServerSpec> Refuse(string message) =>
      Result.Failure<McpServerSpec>(new DomainError("InvalidConfig", message));

  private static Result<JsonObject> RefuseObject(string message) =>
      Result.Failure<JsonObject>(new DomainError("InvalidConfig", message));

  /// <summary>Saves the form: adds a new row (pending - the trust event is a separate,
  ///     deliberate click) or updates the edited one. Editing a server's launch re-opens
  ///     approval: the trust decision was about THAT launch. A store failure lands in
  ///     FormError.</summary>
  public void Save()
  {
    Result<McpServerSpec> spec = ParseSpec();
    FormError = spec.IsSuccess ? null : spec.Error.Message;
    if (!spec.IsSuccess)
    {
      return;
    }

    // Named decision (CA1031): a store fault lands in the form's error state,
    // never escapes - the dialog stays open and the user can retry.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      FormError = Editing is { } editing ? UpdateExisting(editing, spec.Value) : AddNew(spec.Value);
      if (FormError is null)
      {
        IsFormOpen = false;
        Editing = null;
        _ = LoadAsync();
      }
    }
    catch (Exception ex)
    {
      FormError = ex.Message;
    }
#pragma warning restore CA1031
  }

  /// <summary>Writes the spec over the edited row and returns the resulting form error
  ///     (null on success). A changed launch re-opens approval: the trust decision was
  ///     about THAT launch (issue #107).</summary>
  private string? UpdateExisting(McpServerRow editing, McpServerSpec spec)
  {
    Result<McpServerConfig> current = _store.GetAsync(editing.Id, _workspaceId).GetAwaiter().GetResult();
    if (!current.IsSuccess)
    {
      return current.Error.Message;
    }

    McpApprovalState approval = spec.ChangesLaunch(current.Value)
        ? McpApprovalState.Pending
        : current.Value.ApprovalState;
    Result<McpServerConfig> saved = _store.UpdateAsync(
        spec.AppliedTo(current.Value, approval)).GetAwaiter().GetResult();
    return saved.IsSuccess ? null : saved.Error.Message;
  }

  /// <summary>Adds the spec as a new pending row and returns the resulting form error
  ///     (null on success). The trust event is a separate, deliberate click.</summary>
  private string? AddNew(McpServerSpec spec)
  {
    Result<McpServerConfig> saved = _store.AddAsync(
        spec.ToConfig(_workspaceId, McpApprovalState.Pending)).GetAwaiter().GetResult();
    return saved.IsSuccess ? null : saved.Error.Message;
  }

  /// <summary>THE trust event: approves the selected server - it may now connect on
  ///     its first dispatch. A store failure lands in ActionError.</summary>
  private void SetApproval(McpApprovalState state)
  {
    if (Selected is not { } row)
    {
      return;
    }

    // Named decision (CA1031): a store fault lands in the dialog's error state.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<McpServerConfig> current = _store.GetAsync(row.Id, _workspaceId).GetAwaiter().GetResult();
      if (!current.IsSuccess)
      {
        ActionError = current.Error.Message;
        return;
      }

      Result<McpServerConfig> saved = _store.UpdateAsync(
          current.Value with { ApprovalState = state }).GetAwaiter().GetResult();
      if (saved.IsSuccess)
      {
        // The decision log (issue #107): a human approve/revoke is a logged action.
        _ = _store.AppendDecisionAsync(row.Id, state == McpApprovalState.Approved ? "approved" : "revoked",
            null, CancellationToken.None);
      }

      ActionError = saved.IsSuccess ? null : saved.Error.Message;
      if (saved.IsSuccess)
      {
        _ = LoadAsync();
      }
    }
    catch (Exception ex)
    {
      ActionError = ex.Message;
    }
#pragma warning restore CA1031
  }

  /// <summary>The selected server's decision log lines (issue #107): the readable
  ///     side of the trust log. A store fault degrades to an empty list - the log
  ///     display never breaks the dialog.</summary>
  private async Task<IReadOnlyList<string>> LoadDecisionsAsync()
  {
    if (Selected is not { } row)
    {
      return [];
    }

    // Named decision (CA1031): a log read fault lands in the error state, never
    // breaks the dialog.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<IReadOnlyList<McpDecision>> log = await _store.ListDecisionsAsync(row.Id, 20, CancellationToken.None).ConfigureAwait(true);
      return log.IsSuccess
          ? [.. log.Value.Select(d => $"{d.CreatedAt.LocalDateTime:yyyy-MM-dd HH:mm} - {d.Decision}" + (d.Detail is null ? "" : " - " + d.Detail))]
          : [];
    }
    catch (Exception)
    {
      return [];
    }
#pragma warning restore CA1031
  }

  /// <summary>Removes the selected server: the store deletes its token rows in the
  ///     same transaction (the tables' contract). A failure lands in ActionError.</summary>
  private void Remove()
  {
    if (Selected is not { } row)
    {
      return;
    }

    // Named decision (CA1031): a store fault lands in the dialog's error state.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<bool> deleted = _store.DeleteAsync(row.Id, _workspaceId).GetAwaiter().GetResult();
      ActionError = RemoveMessage(deleted);

      Selected = null;
      _ = LoadAsync();
    }
    catch (Exception ex)
    {
      ActionError = ex.Message;
    }
#pragma warning restore CA1031
  }

  /// <summary>The removal outcome's message: null on a real delete, an
  ///     already-gone note when the row was missing, the store's error otherwise.</summary>
  private static string? RemoveMessage(Result<bool> deleted) => deleted switch
  {
    { IsSuccess: true, Value: true } => null,
    { IsSuccess: true } => "The server was already gone.",
    _ => deleted.Error?.Message ?? "the server could not be removed.",
  };
}
