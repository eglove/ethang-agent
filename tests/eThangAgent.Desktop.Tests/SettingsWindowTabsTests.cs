using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.Lsp.ACL;
using eThangAgent.ToolDomain;
using TextBlock = Avalonia.Controls.TextBlock;


namespace eThangAgent.Desktop.Tests;

/// <summary>Settings chrome: the flat settings list is a categorized TabControl
///     (API Keys / Skills / Language servers / Tools / Agents / Advanced / Git)
///     with the validation error and Save/Cancel footer shared outside the tabs. The two lists
///     that apply to every workspace - session files and skill directories - live here; the
///     workspace-scoped ones live in the workspace settings window.</summary>
[Trait("Category", "Process")]
public class SettingsWindowTabsTests
{
  [AvaloniaFact]
  public void Settings_Renders_As_Seven_Categorized_Tabs()
  {
    SettingsWindow window = new();
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");
    Assert.Equal(7, tabs.Items.Count);
    Assert.Collection(tabs.Items,
        item => Assert.Equal("API Keys", Assert.IsType<TabItem>(item).Header),
        item => Assert.Equal("Skills", Assert.IsType<TabItem>(item).Header),
        item => Assert.Equal("Language servers", Assert.IsType<TabItem>(item).Header),
        item => Assert.Equal("Tools", Assert.IsType<TabItem>(item).Header),
        item => Assert.Equal("Agents", Assert.IsType<TabItem>(item).Header),
        item => Assert.Equal("Advanced", Assert.IsType<TabItem>(item).Header),
        item => Assert.Equal("Git", Assert.IsType<TabItem>(item).Header));
  }

  /// <summary>The language-servers page is IN the tab: the rows are bound to the page the
  ///     dialog built, so managing a language server never opens a second window.</summary>
  [AvaloniaFact]
  public void The_Language_Servers_Tab_Holds_The_Page_Itself()
  {
    LanguageServersViewModel page = new(new StubCatalog(), new StubInstaller(), new StubDetector());
    SettingsWindow window = new(new SettingsValues { LanguageServersPage = () => page });
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");

    tabs.SelectedIndex = 2;
    Dispatcher.UIThread.RunJobs();

    Assert.Same(page, ((SettingsViewModel)window.DataContext!).LanguageServersPage);
    Assert.Same(page.Rows, window.GetControl<ItemsControl>("LanguageList").ItemsSource);
  }

  /// <summary>The tools page is IN the tab: the grouped list is bound to the page the dialog
  ///     built, and the dialog's own Save is the only write, so no second window and no second
  ///     Save button exist.</summary>
  [AvaloniaFact]
  public void The_Tools_Tab_Holds_The_Page_Itself()
  {
    ToolsSettingsViewModel page = new(null, () => new PathToolScan([], 0),
        names => [.. names.Select(name => new PathToolResolution(name, null, null))]);
    SettingsWindow window = new(new SettingsValues { ToolsPage = () => page });
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");

    tabs.SelectedIndex = 3;
    Dispatcher.UIThread.RunJobs();

    Assert.Same(page, ((SettingsViewModel)window.DataContext!).ToolsPage);
    Assert.Same(page.Groups, window.GetControl<ItemsControl>("ToolsGroupList").ItemsSource);
    _ = window.GetControl<TextBox>("ToolsSearchBox");
    _ = window.GetControl<TextBox>("ToolsAddNameBox");
    _ = window.GetControl<Button>("ToolsAddNameButton");
    _ = window.GetControl<TextBlock>("ToolsSummaryText");
  }

  /// <summary>A host that wired no tools page says so in the tab rather than offering a
  ///     selection whose Save would go nowhere.</summary>
  [AvaloniaFact]
  public void A_Host_With_No_Tools_Page_Says_So_In_The_Tab()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");

    tabs.SelectedIndex = 3;
    Dispatcher.UIThread.RunJobs();

    Assert.False(((SettingsViewModel)window.DataContext!).HasToolsPage);
    Assert.True(window.GetControl<TextBlock>("ToolsUnavailableText").IsVisible);
    Assert.False(window.GetControl<StackPanel>("ToolsPagePanel").IsVisible);
  }

  [AvaloniaFact]
  public void Provider_Key_Fields_Live_In_The_Api_Keys_Tab()
  {
    SettingsWindow window = new();
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");

    tabs.SelectedIndex = 0;
    Dispatcher.UIThread.RunJobs();
    _ = window.GetControl<TextBox>("OpenRouterKeyBox");
    _ = window.GetControl<CheckBox>("ShowKeysCheck");
    Assert.Equal(0, tabs.SelectedIndex);
  }

  [AvaloniaFact]
  public void A_Configured_Key_Is_Stated_And_The_Key_Field_Is_Hidden()
  {
    SettingsWindow signedIn = new(new SettingsValues { OpenRouterKey = "sk-or-v1-abc" });
    signedIn.Show();
    TabControl tabs = signedIn.GetControl<TabControl>("SettingsTabs");
    tabs.SelectedIndex = 0;
    Dispatcher.UIThread.RunJobs();

    Assert.False(signedIn.GetControl<TextBox>("OpenRouterKeyBox").IsVisible);
    Assert.Equal("Signed in to OpenRouter", signedIn.GetControl<TextBlock>("SignInStatusText").Text);
    Assert.True(signedIn.GetControl<Button>("SignOutButton").IsVisible);

    SettingsWindow signedOut = new(new SettingsValues());
    signedOut.Show();
    TabControl tabsOut = signedOut.GetControl<TabControl>("SettingsTabs");
    tabsOut.SelectedIndex = 0;
    Dispatcher.UIThread.RunJobs();

    Assert.True(signedOut.GetControl<TextBox>("OpenRouterKeyBox").IsVisible);
    Assert.Equal("Not signed in", signedOut.GetControl<TextBlock>("SignInStatusText").Text);
  }

  /// <summary>THE WINDOW'S NAMED PICKERS AND TOGGLES ARE EXACTLY THESE. A settings row that selects
  ///     a model or enables a retired behaviour is one of these two shapes, so the lists below are
  ///     the whole surface: adding one is a deliberate edit here.
  ///     <para>NAMED CONTROLS ONLY: an unnamed checkbox inside a list row template is a row's own
  ///     tick, not a settings choice, and a template part's name is not the window's surface.</para>
  ///     </summary>
  [AvaloniaFact]
  public void TheSettingsWindow_CarriesExactlyTheseNamedPickersAndToggles()
  {
    SettingsWindow window = new();
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");

    // EVERY TAB IS VISITED: a tab's content is realized when it is selected, so a surface read
    // from the opening tab alone would miss every control on the other six.
    List<string> pickers = [];
    List<string> toggles = [];
    for (int index = 0; index < tabs.ItemCount; index++)
    {
      tabs.SelectedIndex = index;
      Dispatcher.UIThread.RunJobs();
      pickers.AddRange(Named(window, "ComboBox"));
      toggles.AddRange(Named(window, "CheckBox"));
    }

    Assert.Equal(["CommitStyleBox", "SkillRegistryTargetBox"], pickers.Distinct().Order(StringComparer.Ordinal));
    Assert.Equal(["ComputerUseCheck", "ShowKeysCheck"], toggles.Distinct().Order(StringComparer.Ordinal));
  }

  /// <summary>The NAMED descendants of one control type, so a comparison states the window's
  ///     surface rather than the order a visual tree happens to walk in.</summary>
  private static string[] Named(Window window, string typeName) =>
      [.. window.GetVisualDescendants()
          .OfType<Control>()
          .Where(control => control.GetType().Name == typeName && control.Name is not null)
          .Select(control => control.Name!)];


  [AvaloniaFact]
  public void Commit_Style_Lives_In_The_Git_Tab()
  {
    SettingsWindow window = new();
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");

    tabs.SelectedIndex = 6;
    Dispatcher.UIThread.RunJobs();
    _ = window.GetControl<ComboBox>("CommitStyleBox");
    Assert.Equal(6, tabs.SelectedIndex);
  }

  [AvaloniaFact]
  public void Footer_With_Save_And_Cancel_Sits_Outside_The_Tabs()
  {
    SettingsWindow window = new();
    window.Show();
    _ = window.GetControl<Button>("SaveButton");
    Button cancel = window.GetControl<Button>("CancelButton");
    _ = window.GetControl<TextBlock>("ValidationErrorText");

    // The footer must not live inside the TabControl (shared across tabs).
    Assert.False(IsDescendantOf(cancel, window.GetControl<TabControl>("SettingsTabs")),
        "Save/Cancel footer must be shared outside the tab control");
  }


  [AvaloniaFact]
  public void Skills_Tab_Carries_The_Registry_Target_Row()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");
    tabs.SelectedIndex = 1;
    Dispatcher.UIThread.RunJobs();
    ComboBox target = window.GetControl<ComboBox>("SkillRegistryTargetBox");
    Assert.NotNull(target);
  }

  /// <summary>The Skills tab edits the two lists that apply to EVERY workspace, and nothing
  ///     workspace-scoped: the workspace lists and the trusted directories live in the
  ///     workspace settings window, which this dialog cannot show because it is reachable with
  ///     no workspace open.</summary>
  [AvaloniaFact]
  public void Skills_Tab_Exposes_The_Two_Global_Lists_And_No_Workspace_List()
  {
    SettingsValues values = new()
    {
      GlobalSessionFiles = [new SessionFileEntry("AGENTS.md", true)],
      GlobalSkillDirectories = [new SessionFileEntry(@"C:\skills", false)],
    };
    SettingsWindow window = new(values);
    window.Show();
    TabControl tabs = window.GetControl<TabControl>("SettingsTabs");
    tabs.SelectedIndex = 1;
    Dispatcher.UIThread.RunJobs();

    SettingsViewModel vm = (SettingsViewModel)window.DataContext!;
    ItemsControl files = window.GetControl<ItemsControl>("GlobalSessionFilesList");
    ItemsControl directories = window.GetControl<ItemsControl>("GlobalSkillDirectoriesList");
    Assert.Same(vm.GlobalSessionFiles, files.ItemsSource);
    Assert.Same(vm.GlobalSkillDirectories, directories.ItemsSource);
    Assert.Equal("AGENTS.md", Assert.Single(vm.GlobalSessionFiles).Path);
    Assert.Equal(@"C:\skills", Assert.Single(vm.GlobalSkillDirectories).Path);
    _ = window.GetControl<Button>("PickGlobalFileButton");
    _ = window.GetControl<Button>("PickGlobalSkillDirectoryButton");

    // No workspace-scoped list and no trusted-directory list anywhere in the dialog: the
    // names those lists carry in the workspace settings window are absent here.
    Assert.DoesNotContain("WorkspaceFilesList", ControlNames(window), StringComparer.Ordinal);
    Assert.DoesNotContain("WorkspaceSkillDirectoriesList", ControlNames(window), StringComparer.Ordinal);
    Assert.DoesNotContain("TrustedDirectoriesList", ControlNames(window), StringComparer.Ordinal);
    Assert.DoesNotContain("PickTrustedDirectoryButton", ControlNames(window), StringComparer.Ordinal);
  }

  /// <summary>Every named control in a window's visual tree, so a test can assert a control
  ///     does NOT exist rather than only that one does.</summary>
  private static List<string> ControlNames(Window window)
      => [.. window.GetVisualDescendants().OfType<Control>()
          .Select(control => control.Name)
          .Where(name => !string.IsNullOrEmpty(name))
          .Select(name => name!)];

  private static bool IsDescendantOf(Avalonia.Visual node, Avalonia.Visual ancestor)
  {
    for (Avalonia.Visual? current = node; current is not null; current = current.GetVisualParent())
    {
      if (ReferenceEquals(current, ancestor))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>The real catalog: it is immutable data, so the tab renders genuine rows.</summary>
  private sealed class StubCatalog : ILanguageServerCatalog
  {
    public IReadOnlyList<LspLanguageRow> All => LanguageServerCatalog.Default.All;

    public LspLanguageRow? ForLanguage(string? languageId) =>
        LanguageServerCatalog.Default.ForLanguage(languageId);
  }

  /// <summary>An installer that reports nothing installed and installs nothing: the tab's
  ///     rows are what this test observes, not a machine's toolchain.</summary>
  private sealed class StubInstaller : ILanguageServerInstaller
  {
    public string InstallRoot => @"C:\cache";

    public Task<LspInstallResult> InstallAsync(string languageId, CancellationToken ct) =>
        throw new NotSupportedException("InstallAsync is outside this test.");

    public Task RemoveAsync(string languageId, CancellationToken ct) =>
        throw new NotSupportedException("RemoveAsync is outside this test.");

    public Task<InstalledLanguageServers> ReadAsync(CancellationToken ct) =>
        Task.FromResult(InstalledLanguageServers.None);

    public string? MissingPrerequisiteExecutable(string languageId) => null;
  }

  /// <summary>Detection that finds nothing: no workspace is walked.</summary>
  private sealed class StubDetector : IWorkspaceLanguageDetector
  {
    public IReadOnlyList<DetectedLanguage> Detect(string workspaceRoot) => [];
  }
}
