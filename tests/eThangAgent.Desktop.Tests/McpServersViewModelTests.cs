using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain.Mcp;

namespace eThangAgent.Desktop.Tests;

/// <summary>The MCP servers dialog's view-model (issue #106): the JSON config form
///     writing through the V15 store, the approval controls (approve / revoke - the
///     trust event), removal (tokens deleted with the row), and the per-server status
///     view fed by the session's SHARED pooled access. Guards fail with structured
///     error text, never exceptions - the dialog stays open. The store and access are
///     real domain objects over fakes; nothing here knows Avalonia exists.</summary>
public class McpServersViewModelTests
{
  // JSON002 fires only in the format/IDE host; the pragma pair is the repo's
  // named decision for hand-written JSON test shapes.
#pragma warning disable JSON002 // Probable JSON string detected
  private const string ValidConfig =
      "{\"server\":\"x\",\"command\":\"npx x\",\"args\":[\"--flag\"],\"env\":{\"K\":\"V\"}}";
#pragma warning restore JSON002 // Probable JSON string detected
  private sealed class FakeStore : IMcpServerStore
  {
    public List<McpServerConfig> Rows { get; } = [];
    public List<McpServerConfig> Updates { get; } = [];
    public List<int> Deletes { get; } = [];
    public bool FailDeletes { get; set; }

    public Task<Result<IReadOnlyList<McpServerConfig>>> ListAsync(string workspaceId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<McpServerConfig>>([.. Rows]));

    public Task<Result<McpServerConfig>> GetAsync(int id, string workspaceId, CancellationToken ct = default) =>
        Task.FromResult(Rows.FirstOrDefault(r => r.Id == id) is { } row
            ? Result.Success(row)
            : Result.Failure<McpServerConfig>(new DomainError("McpServerNotFound", "no")));

    public Task<Result<McpServerConfig>> AddAsync(McpServerConfig server, CancellationToken ct = default)
    {
      McpServerConfig stored = server with { Id = Rows.Count + 1 };
      Rows.Add(stored);
      return Task.FromResult(Result.Success(stored));
    }

    public Task<Result<McpServerConfig>> UpdateAsync(McpServerConfig server, CancellationToken ct = default)
    {
      int index = Rows.FindIndex(r => r.Id == server.Id);
      if (index < 0)
      {
        return Task.FromResult(Result.Failure<McpServerConfig>(new DomainError("McpServerNotFound", "no")));
      }

      Rows[index] = server;
      Updates.Add(server);
      return Task.FromResult(Result.Success(server));
    }

    public Task<Result<bool>> DeleteAsync(int id, string workspaceId, CancellationToken ct = default)
    {
      if (FailDeletes)
      {
        return Task.FromResult(Result.Failure<bool>(new DomainError("StorageUnavailable", "db closed")));
      }

      Deletes.Add(id);
      _ = Rows.RemoveAll(r => r.Id == id);
      return Task.FromResult(Result.Success(true));
    }

    public Task<Result<McpOAuthTokens>> SaveTokensAsync(int serverId, McpOAuthTokens tokens, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(tokens));

    public Task<Result<McpOAuthTokens?>> GetTokensAsync(int serverId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<McpOAuthTokens?>(null));

    public Task<Result<bool>> AppendDecisionAsync(int serverId, string decision, string? detail, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<IReadOnlyList<McpDecision>>> ListDecisionsAsync(int serverId, int take, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<McpDecision>>([]));
  }

  /// <summary>A pooled access over the SAME store - the status view's live source.</summary>
  private sealed class FakeAccess(IMcpServerStore store) : IMcpServerAccess
  {
    public Dictionary<string, (McpConnectionState State, string? Error, string? Stderr)> Live { get; } = [];

    public Task<McpOutcome> ExecuteAsync(McpCommand command, CancellationToken ct = default)
    {
      if (command is McpCommand.ListServers)
      {
        Result<IReadOnlyList<McpServerConfig>> configs =
            store.ListAsync("ws", CancellationToken.None).GetAwaiter().GetResult();
        McpServerStatus[] statuses = [.. (configs.Value ?? []).Select(c =>
        {
          (McpConnectionState State, string? Error, string? Stderr) = Live.GetValueOrDefault(c.Name,
              (McpConnectionState.NotConnected, null, null));
          return new McpServerStatus(c.Name, c.ApprovalState, c.Transport, c.CommandOrUrl,
              State, [], Error, Stderr);
        })];
        return Task.FromResult<McpOutcome>(new McpOutcome.Status(statuses));
      }

      return Task.FromResult<McpOutcome>(new McpOutcome.Failure("InvalidAction", "unused"));
    }
  }

  private static McpServerConfig Row(
      string name = "demo",
      McpTransport transport = McpTransport.Stdio,
      string commandOrUrl = "npx demo",
      McpApprovalState approval = McpApprovalState.Approved,
      string? workspace = null,
      int id = 1) => new(
      id, name, transport, commandOrUrl, "[]", "{}", "{}", workspace,
      approval, null, DateTimeOffset.UtcNow);

  private static (McpServersViewModel Vm, FakeStore Store, FakeAccess Access) Make(
      params McpServerConfig[] rows)
  {
    FakeStore store = new();
    store.Rows.AddRange(rows);
    FakeAccess access = new(store);
    McpServersViewModel vm = new(store, access, "ws");
    return (vm, store, access);
  }

  // ---- load: rows and live status ----

  [Fact]
  public async Task Load_Lists_Configured_Servers_With_Live_Status()
  {
    (McpServersViewModel vm, _, FakeAccess access) = Make(Row(), Row("other", id: 2));
    access.Live["demo"] = (McpConnectionState.Connected, null, "tail");

    await vm.LoadAsync().ConfigureAwait(true);

    Assert.Equal(2, vm.Servers.Count);
    McpServerRow demo = vm.Servers.Single(s => s.Name == "demo");
    Assert.Equal(McpConnectionState.Connected, demo.State);
    Assert.Equal("tail", demo.Stderr);
    Assert.False(vm.IsLoading);
    Assert.Null(vm.LoadError);
  }

  [Fact]
  public async Task Load_Failure_Lands_In_LoadError()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make();
    store.FailDeletes = true; // unused here; use a throwing store instead below

    // Swap in a failing store through the constructor seam: make a VM whose store throws.
    McpServersViewModel failing = new(new ThrowingStore(), new FakeAccess(new ThrowingStore()), "ws");
    await failing.LoadAsync().ConfigureAwait(true);

    Assert.NotNull(failing.LoadError);
    _ = vm;
    _ = store;
  }

  private sealed class ThrowingStore : IMcpServerStore
  {
    public Task<Result<IReadOnlyList<McpServerConfig>>> ListAsync(string workspaceId, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<McpServerConfig>> GetAsync(int id, string workspaceId, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<McpServerConfig>> AddAsync(McpServerConfig server, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<McpServerConfig>> UpdateAsync(McpServerConfig server, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<bool>> DeleteAsync(int id, string workspaceId, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<McpOAuthTokens>> SaveTokensAsync(int serverId, McpOAuthTokens tokens, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<McpOAuthTokens?>> GetTokensAsync(int serverId, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<bool>> AppendDecisionAsync(int serverId, string decision, string? detail, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");

    public Task<Result<IReadOnlyList<McpDecision>>> ListDecisionsAsync(int serverId, int take, CancellationToken ct = default) =>
        throw new InvalidOperationException("db gone");
  }

  // ---- the JSON config form ----

  /// <summary>Opens the add form on the given config text.</summary>
  private static (McpServersViewModel Vm, FakeStore Store) Adding(string json)
  {
    (McpServersViewModel vm, FakeStore store, _) = Make();
    vm.BeginAdd();
    vm.FormJson = json;
    return (vm, store);
  }

  /// <summary>Opens the edit form on a stored row and replaces its config text.</summary>
  private static async Task<(McpServersViewModel Vm, FakeStore Store)> EditingAsync(
      McpServerConfig row, string json)
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(row);
    await vm.LoadAsync().ConfigureAwait(true);
    vm.BeginEdit(vm.Servers[0]);
    vm.FormJson = json;
    return (vm, store);
  }

#pragma warning disable JSON002 // Probable JSON string detected
  [Fact]
  public void Blank_Config_Fails_Validation()
  {
    (McpServersViewModel vm, _) = Adding("");
    Assert.NotNull(vm.FormErrorText);
    Assert.False(vm.SaveCommand.CanExecute(null));
  }

  [Fact]
  public void Malformed_Json_Fails_Validation()
  {
    (McpServersViewModel vm, _) = Adding("{not json");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Config_Must_Be_A_Json_Object()
  {
    (McpServersViewModel vm, _) = Adding("[]");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Missing_Server_Name_Fails_Validation()
  {
    (McpServersViewModel vm, _) = Adding("{\"command\":\"npx x\"}");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Missing_Command_Fails_Validation()
  {
    (McpServersViewModel vm, _) = Adding("{\"server\":\"x\"}");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Http_Transport_Requires_A_Valid_Absolute_Url()
  {
    (McpServersViewModel vm, _) = Adding(
        "{\"server\":\"x\",\"transport\":\"http\",\"command\":\"not a url\"}");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Unknown_Key_Fails_Validation()
  {
    (McpServersViewModel vm, _) = Adding("{\"server\":\"x\",\"command\":\"npx x\",\"bogus\":1}");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Args_Must_Be_A_Json_Array()
  {
    (McpServersViewModel vm, _) = Adding("{\"server\":\"x\",\"command\":\"npx x\",\"args\":{}}");
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Env_And_Headers_Must_Be_Json_Objects()
  {
    (McpServersViewModel vm, _) = Adding("{\"server\":\"x\",\"command\":\"npx x\",\"env\":[]}");
    Assert.NotNull(vm.FormErrorText);

    vm.FormJson = "{\"server\":\"x\",\"command\":\"npx x\",\"headers\":[]}";
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void Valid_Config_Passes_Validation()
  {
    (McpServersViewModel vm, _) = Adding(ValidConfig);
    Assert.Null(vm.FormErrorText);
    Assert.True(vm.SaveCommand.CanExecute(null));
  }

  [Fact]
  public void FormMessage_States_The_Problem_Before_Save()
  {
    (McpServersViewModel vm, _) = Adding("{\"command\":\"npx x\"}");
    Assert.Equal(vm.FormErrorText, vm.FormMessage);
  }

  [Fact]
  public void Action_Is_Implied_And_A_Foreign_Action_Is_Refused()
  {
    (McpServersViewModel vm, _) = Adding(ValidConfig);
    Assert.Null(vm.FormErrorText);

    vm.FormJson = "{\"action\":\"list\",\"server\":\"x\",\"command\":\"npx x\"}";
    Assert.NotNull(vm.FormErrorText);
  }

  [Fact]
  public void McpServers_Snippet_Is_Accepted()
  {
    (McpServersViewModel vm, _) = Adding(
        "{\"mcpServers\":{\"fs\":{\"command\":\"npx\",\"args\":[\"-y\",\"fs\"]}}}");
    Assert.Null(vm.FormErrorText);
    Assert.True(vm.SaveCommand.CanExecute(null));
  }

  [Fact]
  public void McpServers_Snippet_With_Several_Servers_Is_Refused()
  {
    (McpServersViewModel vm, _) = Adding(
        "{\"mcpServers\":{\"a\":{\"command\":\"npx a\"},\"b\":{\"command\":\"npx b\"}}}");
    Assert.NotNull(vm.FormErrorText);
    Assert.Contains("one server at a time", vm.FormErrorText, StringComparison.Ordinal);
  }

  [Fact]
  public void McpServers_Snippet_Reads_Type_As_Transport_And_Url_As_The_Endpoint()
  {
    (McpServersViewModel vm, FakeStore store) = Adding(
        "{\"mcpServers\":{\"remote\":{\"type\":\"http\",\"url\":\"https://x.test/mcp\"}}}");
    Assert.Null(vm.FormErrorText);

    vm.SaveCommand.Execute(null);

    McpServerConfig added = Assert.Single(store.Rows);
    Assert.Equal("remote", added.Name);
    Assert.Equal(McpTransport.Http, added.Transport);
    Assert.Equal("https://x.test/mcp", added.CommandOrUrl);
  }
#pragma warning restore JSON002 // Probable JSON string detected

  // ---- save: add and edit ----

  [Fact]
  public async Task Save_Adds_A_Pending_Server_And_Reloads()
  {
    (McpServersViewModel vm, FakeStore store) = Adding(
                             /*lang=json,strict*/
                             "{\"server\":\"fresh\",\"command\":\"npx fresh\",\"args\":[\"--flag\"]}");
    await vm.LoadAsync().ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig added = Assert.Single(store.Rows);
    Assert.Equal("fresh", added.Name);
    Assert.Equal(McpApprovalState.Pending, added.ApprovalState);
    Assert.Equal(McpTransport.Stdio, added.Transport);
    Assert.Equal("[\"--flag\"]", added.ArgsJson);
    Assert.Equal("ws", added.WorkspaceId);
    Assert.False(vm.IsFormOpen);
    await Task.Delay(50, TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = Assert.Single(vm.Servers);
  }

  [Fact]
  public void Scope_Global_Adds_A_Global_Row()
  {
    (McpServersViewModel vm, FakeStore store) = Adding(
                             /*lang=json,strict*/
                             "{\"server\":\"g\",\"command\":\"npx g\",\"scope\":\"global\"}");

    vm.SaveCommand.Execute(null);

    McpServerConfig added = Assert.Single(store.Rows);
    Assert.Null(added.WorkspaceId);
  }

  [Fact]
  public async Task Save_Editing_Identity_Reopens_Approval()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx DIFFERENT\"}").ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Pending, updated.ApprovalState);
    Assert.Equal("npx DIFFERENT", updated.CommandOrUrl);
  }

  [Fact]
  public async Task Save_Editing_Env_Reopens_Approval()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx demo\",\"env\":{\"K\":\"V\"}}").ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Pending, updated.ApprovalState);
    Assert.Equal(/*lang=json,strict*/ "{\"K\":\"V\"}", updated.EnvJson);
  }

  [Fact]
  public async Task Save_Editing_Args_Reopens_Approval()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx demo\",\"args\":[\"--flag\"]}").ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Pending, updated.ApprovalState);
  }

  [Fact]
  public async Task Save_Editing_Headers_Reopens_Approval()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx demo\",\"headers\":{\"K\":\"V\"}}").ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Pending, updated.ApprovalState);
  }

  [Fact]
  public async Task Save_Editing_PinnedVersion_Reopens_Approval()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx demo\",\"pinnedVersion\":\"2.0.0\"}").ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Pending, updated.ApprovalState);
    Assert.Equal("2.0.0", updated.PinnedVersion);
  }

  [Fact]
  public async Task Save_Editing_Gate_Keeps_Approval()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx demo\",\"gate\":\"mutating\"}").ConfigureAwait(true);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Approved, updated.ApprovalState);
    Assert.Equal(McpGateMode.Mutating, updated.GateMode);
  }

  [Fact]
  public async Task Save_Editing_Nothing_Trustworthy_Keeps_Approval()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(Row(approval: McpApprovalState.Approved));
    await vm.LoadAsync().ConfigureAwait(true);
    vm.BeginEdit(vm.Servers[0]);

    vm.SaveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Approved, updated.ApprovalState);
    Assert.Equal("demo", updated.Name);
    Assert.Equal("npx demo", updated.CommandOrUrl);
  }

  [Fact]
  public async Task Save_Editing_Refuses_A_Scope()
  {
    (McpServersViewModel vm, FakeStore store) = await EditingAsync(
        Row(approval: McpApprovalState.Approved),
                             /*lang=json,strict*/
                             "{\"server\":\"demo\",\"command\":\"npx demo\",\"scope\":\"global\"}").ConfigureAwait(true);

    Assert.NotNull(vm.FormErrorText);
    vm.SaveCommand.Execute(null);
    Assert.Empty(store.Updates);
  }

  [Fact]
  public async Task BeginEdit_Prefills_The_Stored_Config_As_Json()
  {
    McpServerConfig stored = new(1, "demo", McpTransport.Stdio, "npx demo",
        "[\"--flag\"]", /*lang=json,strict*/ "{\"K\":\"V\"}", /*lang=json,strict*/ "{\"H\":\"1\"}",
        "ws", McpApprovalState.Approved, "1.2.3", DateTimeOffset.UtcNow, McpGateMode.Mutating);
    (McpServersViewModel vm, _, _) = Make(stored);
    await vm.LoadAsync().ConfigureAwait(true);

    vm.BeginEdit(vm.Servers[0]);

    Assert.Null(vm.FormErrorText);
    Assert.Contains("\"server\": \"demo\"", vm.FormJson, StringComparison.Ordinal);
    Assert.Contains("\"command\": \"npx demo\"", vm.FormJson, StringComparison.Ordinal);
    Assert.Contains("\"--flag\"", vm.FormJson, StringComparison.Ordinal);
    Assert.Contains("\"K\": \"V\"", vm.FormJson, StringComparison.Ordinal);
    Assert.Contains("\"H\": \"1\"", vm.FormJson, StringComparison.Ordinal);
    Assert.Contains("\"pinnedVersion\": \"1.2.3\"", vm.FormJson, StringComparison.Ordinal);
    Assert.Contains("\"gate\": \"mutating\"", vm.FormJson, StringComparison.Ordinal);
    Assert.DoesNotContain("\"scope\"", vm.FormJson, StringComparison.Ordinal);
  }

  [Fact]
  public void Save_With_Invalid_Form_Does_Not_Touch_The_Store()
  {
    (McpServersViewModel vm, FakeStore store) = Adding(/*lang=json,strict*/ "{\"command\":\"npx x\"}");

    vm.SaveCommand.Execute(null);

    Assert.Empty(store.Rows);
    Assert.NotNull(vm.FormError);
  }

  // ---- approval controls (the trust event) ----

  [Fact]
  public async Task Approve_Marks_The_Selected_Server_Approved()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(Row(approval: McpApprovalState.Pending));
    await vm.LoadAsync().ConfigureAwait(true);
    vm.Selected = vm.Servers[0];

    vm.ApproveCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Approved, updated.ApprovalState);
    Assert.Null(vm.ActionError);
  }

  [Fact]
  public async Task Revoke_Marks_The_Selected_Server_Revoked()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(Row(approval: McpApprovalState.Approved));
    await vm.LoadAsync().ConfigureAwait(true);
    vm.Selected = vm.Servers[0];

    vm.RevokeCommand.Execute(null);

    McpServerConfig updated = Assert.Single(store.Updates);
    Assert.Equal(McpApprovalState.Revoked, updated.ApprovalState);
  }

  [Fact]
  public async Task Approve_Without_Selection_Is_A_No_Op()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(Row());
    await vm.LoadAsync().ConfigureAwait(true);

    vm.ApproveCommand.Execute(null);

    Assert.Empty(store.Updates);
  }

  // ---- removal (tokens deleted with the row - the store's contract) ----

  [Fact]
  public async Task Remove_Deletes_The_Selected_Row()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(Row(), Row("other", id: 2));
    await vm.LoadAsync().ConfigureAwait(true);
    vm.Selected = vm.Servers.Single(s => s.Name == "demo");

    vm.RemoveCommand.Execute(null);

    Assert.Equal([1], store.Deletes);
    Assert.Null(vm.ActionError);
  }

  [Fact]
  public async Task Remove_Failure_Lands_In_ActionError()
  {
    (McpServersViewModel vm, FakeStore store, _) = Make(Row());
    store.FailDeletes = true;
    await vm.LoadAsync().ConfigureAwait(true);
    vm.Selected = vm.Servers[0];

    vm.RemoveCommand.Execute(null);

    Assert.NotNull(vm.ActionError);
    Assert.Equal("db closed", vm.ActionError);
  }

  [Fact]
  public void Commands_Start_Disabled_Without_A_Selection()
  {
    (McpServersViewModel vm, _, _) = Make();
    Assert.False(vm.RemoveCommand.CanExecute(null));
    Assert.False(vm.ApproveCommand.CanExecute(null));
    Assert.False(vm.RevokeCommand.CanExecute(null));
    Assert.False(vm.SaveCommand.CanExecute(null)); // no form open
  }
};
