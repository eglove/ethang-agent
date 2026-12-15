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

/// <summary>Settings chrome: the app-wide settings window is a desktop-sized shell with a sidebar
///     of seven pages (API Keys / Skills / Language servers / Tools / Agents / Advanced / Git), one
///     page visible at a time, and the validation error and Save/Cancel footer shared outside the
///     pages. The lists that apply to every workspace - session files, skill directories and
///     workflow directories - live here; the workspace-scoped ones live in the workspace settings
///     window.</summary>
[Trait("Category", "Process")]
public class SettingsWindowPagesTests
{
  /// <summary>Every sidebar entry with the page it shows: the nav button, its label, and the
  ///     page root the button makes visible.</summary>
  private static readonly (string Button, string Label, string Page)[] Pages =
  [
      ("ApiKeysPageButton", "API Keys", "ApiKeysPageScroll"),
      ("SkillsPageButton", "Skills", "SkillsPageScroll"),
      ("LanguageServersPageButton", "Language servers", "LanguageServersPageContent"),
      ("ToolsPageButton", "Tools", "ToolsPageContent"),
      ("AgentsPageButton", "Agents", "AgentsPageScroll"),
      ("AdvancedPageButton", "Advanced", "AdvancedPageScroll"),
      ("GitPageButton", "Git", "GitPageScroll"),
  ];

  [AvaloniaFact]
  public void The_Sidebar_Lists_Seven_Pages()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    string[] labels = [.. Pages.Select(page => Label(window, page.Button))];
    bool allNavItems = Pages.All(page => window.GetControl<Button>(page.Button).Classes.Contains("nav-item"));
    window.Close();

    Assert.Equal(["API Keys", "Skills", "Language servers", "Tools", "Agents", "Advanced", "Git"], labels);
    Assert.True(allNavItems, "every sidebar entry must carry the nav-item style class");
  }

  [AvaloniaFact]
  public void The_Window_Opens_On_The_Api_Keys_Page()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    bool[] visible = [.. Pages.Select(page => window.GetControl<Control>(page.Page).IsVisible)];
    window.Close();

    Assert.Equal([true, false, false, false, false, false, false], visible);
  }

  [AvaloniaFact]
  public void Clicking_A_Sidebar_Entry_Shows_Only_That_Page()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    List<string> wrong = [];
    foreach ((string button, _, string page) in Pages)
    {
      ShowPage(window, button);
      foreach ((string otherButton, _, string otherPage) in Pages)
      {
        bool expected = otherPage == page;
        if (window.GetControl<Control>(otherPage).IsVisible != expected)
        {
          wrong.Add($"{button} left {otherPage} at IsVisible={!expected}");
        }

        if (window.GetControl<Button>(otherButton).Classes.Contains("selected") != expected)
        {
          wrong.Add($"{button} left {otherButton} at selected={!expected}");
        }
      }
    }

    window.Close();
    Assert.Empty(wrong);
  }

  [AvaloniaFact]
  public void TheWindow_IsDesktopSized()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();
    double width = window.Width;
    double height = window.Height;
    double minWidth = window.MinWidth;
    double minHeight = window.MinHeight;
    bool resizable = window.CanResize;
    window.Close();

    Assert.True(width >= 900, $"the settings window opens at {width} wide");
    Assert.True(height >= 700, $"the settings window opens at {height} tall");
    Assert.True(minWidth >= 800, $"the settings window shrinks to {minWidth} wide");
    Assert.True(minHeight >= 500, $"the settings window shrinks to {minHeight} tall");
    Assert.True(resizable);
  }

  /// <summary>The language-servers page is IN the window: the rows are bound to the page the
  ///     dialog built, so managing a language server never opens a second window.</summary>
  [AvaloniaFact]
  public void The_Language_Servers_Page_Holds_The_Page_Itself()
  {
    LanguageServersViewModel page = new(new StubCatalog(), new StubInstaller(), new StubDetector());
    SettingsWindow window = new(new SettingsValues { LanguageServersPage = () => page });
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "LanguageServersPageButton");

    Assert.Same(page, ((SettingsViewModel)window.DataContext!).LanguageServersPage);
    Assert.Same(page.Rows, window.GetControl<ItemsControl>("LanguageList").ItemsSource);
    window.Close();
  }

  /// <summary>The tools page is IN the window: the grouped list is bound to the page the dialog
  ///     built, and the dialog's own Save is the only write, so no second window and no second
  ///     Save button exist.</summary>
  [AvaloniaFact]
  public void The_Tools_Page_Holds_The_Page_Itself()
  {
    ToolsSettingsViewModel page = new(null, () => new PathToolScan([], 0),
        names => [.. names.Select(name => new PathToolResolution(name, null, null))]);
    SettingsWindow window = new(new SettingsValues { ToolsPage = () => page });
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "ToolsPageButton");

    Assert.Same(page, ((SettingsViewModel)window.DataContext!).ToolsPage);
    Assert.Same(page.Groups, window.GetControl<ItemsControl>("ToolsGroupList").ItemsSource);
    _ = window.GetControl<TextBox>("ToolsSearchBox");
    _ = window.GetControl<TextBox>("ToolsAddNameBox");
    _ = window.GetControl<Button>("ToolsAddNameButton");
    _ = window.GetControl<TextBlock>("ToolsSummaryText");
    window.Close();
  }

  /// <summary>A host that wired no tools page says so in the page rather than offering a
  ///     selection whose Save would go nowhere.</summary>
  [AvaloniaFact]
  public void A_Host_With_No_Tools_Page_Says_So_In_The_Page()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "ToolsPageButton");

    Assert.False(((SettingsViewModel)window.DataContext!).HasToolsPage);
    Assert.True(window.GetControl<TextBlock>("ToolsUnavailableText").IsVisible);
    Assert.False(window.GetControl<StackPanel>("ToolsPagePanel").IsVisible);
    window.Close();
  }

  [AvaloniaFact]
  public void Provider_Key_Fields_Live_In_The_Api_Keys_Page()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "ApiKeysPageButton");
    _ = window.GetControl<TextBox>("OpenRouterKeyBox");
    _ = window.GetControl<CheckBox>("ShowKeysCheck");
    Assert.True(window.GetControl<Control>("ApiKeysPageScroll").IsVisible);
    window.Close();
  }

  [AvaloniaFact]
  public void A_Configured_Key_Is_Stated_And_The_Key_Field_Is_Hidden()
  {
    SettingsWindow signedIn = new(new SettingsValues { OpenRouterKey = "sk-or-v1-abc" });
    signedIn.Show();
    Dispatcher.UIThread.RunJobs();

    Assert.False(signedIn.GetControl<TextBox>("OpenRouterKeyBox").IsVisible);
    Assert.Equal("Signed in to OpenRouter", signedIn.GetControl<TextBlock>("SignInStatusText").Text);
    Assert.True(signedIn.GetControl<Button>("SignOutButton").IsVisible);
    signedIn.Close();

    SettingsWindow signedOut = new(new SettingsValues());
    signedOut.Show();
    Dispatcher.UIThread.RunJobs();

    Assert.True(signedOut.GetControl<TextBox>("OpenRouterKeyBox").IsVisible);
    Assert.Equal("Not signed in", signedOut.GetControl<TextBlock>("SignInStatusText").Text);
    signedOut.Close();
  }

  /// <summary>THE WINDOW'S NAMED PICKERS AND TOGGLES ARE EXACTLY THESE. A settings row that
  ///     selects a model or enables a retired behaviour is one of these two shapes, so the lists
  ///     below are the whole surface: adding one is a deliberate edit here.
  ///     <para>NAMED CONTROLS ONLY: an unnamed checkbox inside a list row template is a row's own
  ///     tick, not a settings choice, and a template part's name is not the window's surface.</para>
  ///     </summary>
  [AvaloniaFact]
  public void TheSettingsWindow_CarriesExactlyTheseNamedPickersAndToggles()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    List<string> pickers = [];
    List<string> toggles = [];
    foreach ((string button, _, _) in Pages)
    {
      ShowPage(window, button);
      pickers.AddRange(Named(window, "ComboBox"));
      toggles.AddRange(Named(window, "CheckBox"));
    }

    window.Close();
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
  public void Commit_Style_Lives_In_The_Git_Page()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "GitPageButton");
    _ = window.GetControl<ComboBox>("CommitStyleBox");
    bool gitVisible = window.GetControl<Control>("GitPageScroll").IsVisible;
    window.Close();

    Assert.True(gitVisible);
  }

  [AvaloniaFact]
  public void Footer_With_Save_And_Cancel_Sits_Outside_The_Pages()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();
    _ = window.GetControl<Button>("SaveButton");
    Button cancel = window.GetControl<Button>("CancelButton");
    _ = window.GetControl<TextBlock>("ValidationErrorText");

    bool insidePages = IsDescendantOf(cancel, window.GetControl<Panel>("PagesPanel"));
    window.Close();

    Assert.False(insidePages, "Save/Cancel footer must be shared outside the pages");
  }

  [AvaloniaFact]
  public void Skills_Page_Carries_The_Registry_Target_Row()
  {
    SettingsWindow window = new(new SettingsValues());
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "SkillsPageButton");
    ComboBox target = window.GetControl<ComboBox>("SkillRegistryTargetBox");
    window.Close();

    Assert.NotNull(target);
  }

  /// <summary>The Skills page edits the lists that apply to EVERY workspace, and nothing
  ///     workspace-scoped: the workspace lists and the trusted directories live in the workspace
  ///     settings window, which this dialog cannot show because it is reachable with no workspace
  ///     open.</summary>
  [AvaloniaFact]
  public void Skills_Page_Exposes_The_Global_Lists_And_No_Workspace_List()
  {
    SettingsValues values = new()
    {
      GlobalSessionFiles = [new SessionFileEntry("AGENTS.md", true)],
      GlobalSkillDirectories = [new SessionFileEntry(@"C:\skills", false)],
    };
    SettingsWindow window = new(values);
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "SkillsPageButton");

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
    window.Close();
  }

  /// <summary>An installed language offers Remove and no Install: the button is bound to the
  ///     row's own install availability, so the window must not show it beside Remove.</summary>
  [AvaloniaFact]
  public void The_Language_Servers_Page_Hides_Install_For_An_Installed_Language()
  {
    LanguageServersViewModel page = new(new StubCatalog(), new InstalledOnlyInstaller("typescript"),
        new StubDetector());
    SettingsWindow window = new(new SettingsValues { LanguageServersPage = () => page });
    window.Show();
    Dispatcher.UIThread.RunJobs();

    ShowPage(window, "LanguageServersPageButton");

    LanguageServerRowViewModel installed = page.Rows.Single(row => row.LanguageId == "typescript");
    LanguageServerRowViewModel absent = page.Rows.Single(row => row.LanguageId == "rust");
    Assert.Equal(LanguageServerStatus.Installed, installed.Status);
    Assert.Equal(LanguageServerStatus.NotInstalled, absent.Status);

    Button installForInstalled = InstallButtonFor(window, installed);
    Button installForAbsent = InstallButtonFor(window, absent);
    bool installedVisible = installForInstalled.IsVisible;
    bool absentVisible = installForAbsent.IsVisible;
    window.Close();

    Assert.False(installedVisible, "an installed language must not offer Install");
    Assert.True(absentVisible, "a language that is not installed must offer Install");
  }

  /// <summary>The Install button one row's template realized, found by the row it is bound to.</summary>
  private static Button InstallButtonFor(SettingsWindow window, LanguageServerRowViewModel row) =>
      window.GetVisualDescendants().OfType<Button>()
          .Single(button => button.Name == "InstallButton" && ReferenceEquals(button.DataContext, row));

  /// <summary>Switches the window to one page through its sidebar entry, the way a click does.
  ///     </summary>
  private static void ShowPage(SettingsWindow window, string buttonName)
  {
    window.GetControl<Button>(buttonName).Command!.Execute(null);
    Dispatcher.UIThread.RunJobs();
  }

  /// <summary>The text a sidebar entry shows beside its icon.</summary>
  private static string Label(SettingsWindow window, string buttonName) =>
      ((StackPanel)window.GetControl<Button>(buttonName).Content!)
          .Children.OfType<TextBlock>().Single().Text ?? string.Empty;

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

  /// <summary>The real catalog: it is immutable data, so the page renders genuine rows.</summary>
  private sealed class StubCatalog : ILanguageServerCatalog
  {
    public IReadOnlyList<LspLanguageRow> All => LanguageServerCatalog.Default.All;

    public LspLanguageRow? ForLanguage(string? languageId) =>
        LanguageServerCatalog.Default.ForLanguage(languageId);
  }

  /// <summary>An installer that reports nothing installed and installs nothing: the page's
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

  /// <summary>An installer whose store names one language installed at its pinned version and
  ///     nothing else: the page's rows then resolve to Installed and NotInstalled without a
  ///     machine's toolchain or a download.</summary>
  private sealed class InstalledOnlyInstaller(string languageId) : ILanguageServerInstaller
  {
    public string InstallRoot => @"C:\cache";

    public Task<LspInstallResult> InstallAsync(string languageId, CancellationToken ct) =>
        throw new NotSupportedException("InstallAsync is outside this test.");

    public Task RemoveAsync(string languageId, CancellationToken ct) =>
        throw new NotSupportedException("RemoveAsync is outside this test.");

    public Task<InstalledLanguageServers> ReadAsync(CancellationToken ct) =>
        Task.FromResult(InstalledLanguageServers.From(
            [new InstalledLanguageServer(languageId, LspServerCatalog.ForLanguage(languageId)!.Version)]));

    public string? MissingPrerequisiteExecutable(string languageId) => null;
  }

  /// <summary>Detection that finds nothing: no workspace is walked.</summary>
  private sealed class StubDetector : IWorkspaceLanguageDetector
  {
    public IReadOnlyList<DetectedLanguage> Detect(string workspaceRoot) => [];
  }
}
