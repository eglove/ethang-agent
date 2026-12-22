using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The settings tool contract: strict input, fixed output lines, errors as results.</summary>
public sealed class SettingsToolTests
{
  private static SettingsTool Make(FakeSettingsAccess access) => new(access.AsAccess());

  private static RawToolInput Args(string json) => new("settings", json);

  [Fact]
  public async Task List_RendersEntries_AndTheEmptyState()
  {
    FakeSettingsAccess access = new();
    access.Seed("skill_directories", "workspace", "C:/skills", enabled: true);
    ToolResult configured = await Make(access).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"list\",\"kind\":\"skill_directories\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(configured.IsError);
    Assert.Contains("[settings] workspace skill_directories", configured.Content, StringComparison.Ordinal);
    Assert.Contains("- C:/skills (enabled)", configured.Content, StringComparison.Ordinal);

    ToolResult empty = await Make(new FakeSettingsAccess()).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"list\",\"kind\":\"session_files\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(empty.IsError);
    Assert.Contains("[settings] workspace session_files: none configured", empty.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task List_WithoutKind_ListsAllThreeKinds()
  {
    ToolResult result = await Make(new FakeSettingsAccess()).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"list\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("session_files", result.Content, StringComparison.Ordinal);
    Assert.Contains("skill_directories", result.Content, StringComparison.Ordinal);
    Assert.Contains("workflow_directories", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Add_RendersTheAddedLine_AndReportsAnExistingEntry()
  {
    FakeSettingsAccess access = new();
    ToolResult added = await Make(access).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"add\",\"kind\":\"skill_directories\",\"path\":\"C:/skills\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(added.IsError);
    Assert.Contains("[settings] added C:/skills to workspace skill_directories", added.Content, StringComparison.Ordinal);

    ToolResult again = await Make(access).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"add\",\"kind\":\"skill_directories\",\"path\":\"C:/skills\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(again.IsError);
    Assert.Contains("already configured", again.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Remove_RendersTheRemovedLine_And_MissingIsAnError()
  {
    FakeSettingsAccess access = new();
    access.Seed("session_files", "global", "C:/notes.md", enabled: true);
    ToolResult removed = await Make(access).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"remove\",\"kind\":\"session_files\",\"scope\":\"global\",\"path\":\"C:/notes.md\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(removed.IsError);
    Assert.Contains("[settings] removed C:/notes.md from global session_files", removed.Content, StringComparison.Ordinal);

    ToolResult missing = await Make(access).ExecuteAsync(
        Args(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"remove\",\"kind\":\"session_files\",\"scope\":\"global\",\"path\":\"C:/notes.md\"}"),
        TestContext.Current.CancellationToken);
    Assert.True(missing.IsError);
    Assert.Contains("Error [NotFound]", missing.Content, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(/*lang=json,strict*/ "{\"action\":\"list\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"Bogus\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"add\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"add\",\"kind\":\"skill_directories\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"add\",\"kind\":\"bogus\",\"path\":\"C:/x\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"list\",\"scope\":\"both\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":30,\"action\":\"list\",\"extra\":1}")]
  public async Task StrictInputValidation(string args)
  {
    ToolResult result = await Make(new FakeSettingsAccess()).ExecuteAsync(Args(args), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
  }
}

/// <summary>In-memory settings access: the tool's contract is what is under test here.</summary>
internal sealed class FakeSettingsAccess
{
  private readonly Dictionary<(string Kind, string Scope), List<SettingEntry>> _lists = [];

  public void Seed(string kind, string scope, string path, bool enabled) =>
      Entries(kind, scope).Add(new SettingEntry(path, enabled));

  public ISettingsAccess AsAccess() => new Impl(this);

  private List<SettingEntry> Entries(string kind, string scope)
  {
    if (!_lists.TryGetValue((kind, scope), out List<SettingEntry>? list))
    {
      list = [];
      _lists[(kind, scope)] = list;
    }

    return list;
  }

  private sealed class Impl(FakeSettingsAccess owner) : ISettingsAccess
  {
    public Task<Result<IReadOnlyList<SettingEntry>>> ListAsync(string kind, string scope, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<SettingEntry>>([.. owner.Entries(kind, scope)]));

    public Task<Result<string>> AddAsync(string kind, string scope, string path, CancellationToken ct = default)
    {
      List<SettingEntry> list = owner.Entries(kind, scope);
      int index = list.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
      if (index >= 0)
      {
        list[index] = list[index] with { Enabled = true };
        return Task.FromResult(Result.Success(path));
      }

      list.Add(new SettingEntry(path, true));
      return Task.FromResult(Result.Success(path));
    }

    public Task<Result<string>> RemoveAsync(string kind, string scope, string path, CancellationToken ct = default)
    {
      List<SettingEntry> list = owner.Entries(kind, scope);
      int index = list.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
      if (index < 0)
      {
        return Task.FromResult(Result.Failure<string>(new DomainError("NotFound", $"'{path}' is not configured in {scope} {kind}.")));
      }

      list.RemoveAt(index);
      return Task.FromResult(Result.Success(path));
    }
  }
}
