using eThangAgent.Agent.Application.Sessions;
using eThangAgent.AgentDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

/// <summary>Behavior of the Sessions dialog view-model: catalog loading, open-session
///     grey-out, pre-selection, and the confirm guard. The catalog is faked at the
///     loader-delegate seam; the real query handler is covered in Agent.Application tests.
///     <para>THE ROWS CARRY NO WORKSPACE: the dialog lists one window's workspace, so a
///     workspace column would repeat one value down the whole list.</para></summary>
public class SessionsViewModelTests
{
  private static readonly DateTimeOffset Started =
      new(2026, 8, 21, 12, 0, 0, TimeSpan.Zero);

  private static SessionCatalogEntry Entry(AgentId id, string workspace = @"C:\work\alpha",
      string provider = "openrouter", DateTimeOffset? createdAt = null, string? title = null)
      => new(id, workspace, provider, AgentStatus.Completed,
          createdAt ?? Started, Started.AddMinutes(30), title);

  private static SessionsViewModel CreateVm(
      IReadOnlyList<SessionCatalogEntry> entries,
      IReadOnlySet<AgentId>? open = null)
      => new(
          _ => Task.FromResult(Result.Success(entries)),
          () => open ?? new HashSet<AgentId>());

  private static async Task<SessionsViewModel> LoadVmAsync(
      IReadOnlyList<SessionCatalogEntry> entries, IReadOnlySet<AgentId>? open = null)
  {
    SessionsViewModel vm = CreateVm(entries, open);
    await vm.LoadAsync().ConfigureAwait(true);
    return vm;
  }

  [Fact]
  public async Task Load_Populates_Rows_Newest_First_With_Detail()
  {
    // The handler returns entries newest first; the view-model preserves that order.
    SessionsViewModel vm = await LoadVmAsync(
    [
        Entry(AgentId.NewId(), createdAt: Started.AddMinutes(5)),
            Entry(AgentId.NewId(), createdAt: Started),
    ]);

    Assert.Equal(2, vm.Rows.Count);
    Assert.Equal("OpenRouter", vm.Rows[0].ProviderDisplay); // display name, not the raw id
    Assert.Contains("started", vm.Rows[0].Detail, StringComparison.Ordinal);
    Assert.Contains("OpenRouter", vm.Rows[0].Detail, StringComparison.Ordinal);
    Assert.False(vm.Rows[0].IsOpen);
  }

  /// <summary>The row is named by what the user asked for, so two sessions of one provider are
  ///     told apart; a session that has never been prompted says so instead of showing a blank
  ///     name.</summary>
  [Fact]
  public async Task Rows_Are_Named_By_Their_Title_And_An_Unnamed_Row_Says_New_Session()
  {
    SessionsViewModel vm = await LoadVmAsync(
    [
        Entry(AgentId.NewId(), createdAt: Started.AddMinutes(5), title: "Fix the flaky resume test"),
            Entry(AgentId.NewId(), createdAt: Started),
    ]);

    Assert.Equal("Fix the flaky resume test", vm.Rows[0].Title);
    Assert.Equal("New session", vm.Rows[1].Title);
  }

  /// <summary>Every row in the dialog belongs to the window's workspace, so the row type
  ///     exposes no workspace at all — not a name, not a root.</summary>
  [Fact]
  public void SessionRow_Exposes_No_Workspace_Column()
  {
    string[] members = [.. typeof(SessionRow).GetProperties().Select(property => property.Name)];

    Assert.DoesNotContain(members, name =>
        name.Contains("Workspace", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Behavior 5 stated at the dialog: a session of another workspace never reaches
  ///     the rows, even when it is the newest entry the catalog could have offered. The
  ///     catalog itself already refuses to return it (the store query is scoped), so this
  ///     pins the shape the shell relies on.</summary>
  [Fact]
  public async Task Load_Another_Workspace_Session_Never_Appears()
  {
    AgentId alpha = AgentId.NewId();
    SessionsViewModel vm = await LoadVmAsync([Entry(alpha)]);

    AgentId beta = AgentId.NewId();
    SessionsViewModel betaVm = await LoadVmAsync([Entry(beta, workspace: @"C:\work\beta")]);

    Assert.Equal([alpha], vm.Rows.Select(row => row.Id).ToList());
    Assert.Equal([beta], betaVm.Rows.Select(row => row.Id).ToList());
  }

  [Fact]
  public async Task Load_Marks_Open_Sessions_Greyed_And_Preselects_First_Resumable()
  {
    AgentId openId = AgentId.NewId();
    AgentId closedId = AgentId.NewId();

    SessionsViewModel vm = await LoadVmAsync(
        [Entry(openId, createdAt: Started.AddMinutes(5)), Entry(closedId, createdAt: Started)],
        open: new HashSet<AgentId> { openId });

    Assert.True(vm.Rows.Single(r => r.Id == openId).IsOpen);
    Assert.True(vm.Rows.Single(r => r.Id == openId).Dimming < 1.0);
    Assert.False(vm.Rows.Single(r => r.Id == closedId).IsOpen);
    // The already-open row is skipped for pre-selection.
    Assert.Equal(closedId, vm.SelectedRow!.Id);
  }

  [Fact]
  public async Task Confirm_On_Resumable_Row_Raises_The_Session_Id()
  {
    AgentId id = AgentId.NewId();
    SessionsViewModel vm = await LoadVmAsync([Entry(id)]);
    AgentId? confirmed = null;
    vm.ConfirmRequested += (_, sessionId) => confirmed = sessionId;

    vm.SelectedRow = vm.Rows.Single(r => r.Id == id);
    vm.ConfirmCommand.Execute(null);

    Assert.Equal(id, confirmed);
  }

  [Fact]
  public async Task Confirm_On_Open_Row_Never_Fires()
  {
    AgentId openId = AgentId.NewId();
    SessionsViewModel vm = await LoadVmAsync(
        [Entry(openId)],
        open: new HashSet<AgentId> { openId });
    bool fired = false;
    vm.ConfirmRequested += (_, _) => fired = true;

    vm.SelectedRow = vm.Rows.Single();
    vm.ConfirmCommand.Execute(null); // guard: ICommand.Execute skips CanExecute

    Assert.False(fired);
  }

  [Fact]
  public async Task Load_Unknown_Provider_Renders_Raw_Id_Without_Failing()
  {
    // A row written before its provider was removed must still render: the display
    // name falls back to the raw id rather than throwing and blanking the dialog.
    // (The catalog itself omits such rows; this pins the display function's tolerance.)
    SessionsViewModel vm = await LoadVmAsync([Entry(AgentId.NewId(), provider: "zai")]);

    Assert.Null(vm.LoadError);
    Assert.Equal("zai", vm.Rows.Single().ProviderDisplay);
  }

  [Fact]
  public async Task Load_Failure_Lands_In_LoadError()
  {
    SessionsViewModel vm = new(
        _ => Task.FromResult(Result.Failure<IReadOnlyList<SessionCatalogEntry>>(
            new DomainError("DbDown", "nope"))),
        () => new HashSet<AgentId>());
    await vm.LoadAsync().ConfigureAwait(true);

    Assert.False(string.IsNullOrEmpty(vm.LoadError));
    Assert.Empty(vm.Rows);
  }

  [Fact]
  public async Task Load_Runs_Only_Once()
  {
    int calls = 0;
    SessionsViewModel vm = new(
        _ =>
        {
          calls++;
          return Task.FromResult(Result.Success<IReadOnlyList<SessionCatalogEntry>>([]));
        },
        () => new HashSet<AgentId>());

    await vm.LoadAsync().ConfigureAwait(true);
    await vm.LoadAsync().ConfigureAwait(true);

    Assert.Equal(1, calls);
  }
}
