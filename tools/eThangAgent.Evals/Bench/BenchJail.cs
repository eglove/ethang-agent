using System.Diagnostics;
using System.Globalization;
using System.Security;

namespace eThangAgent.Evals;

/// <summary>The isolation an arm runs inside: a dedicated low-privilege local account that can
///     read the eval tool's own copy of its binaries, read and write its own run directory, and
///     nothing else.
///     <para>THE ACCOUNT IS DENIED READ ON THE REPOSITORY AND ON THE DEVELOPER'S PROFILE, so a
///     model that wanders the filesystem cannot find the task definitions, the verifiers, or
///     another run's workspace. Each run directory carries its own access list with inheritance
///     removed, so one run cannot read another. The account is a member of no privileged group.
///     </para></summary>
internal sealed class BenchJail
{
  /// <summary>The local account arms run under.</summary>
  public const string AccountName = "eThangBench";

  /// <summary>The absolute path of the PowerShell used for account and ACL work.</summary>
  private static string PwshPath { get; } = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");

  private readonly string _password;
  private readonly string _runsRoot;

  private BenchJail(string password, string binDir, string runsRoot)
  {
    _password = password;
    BinDirectory = binDir;
    _runsRoot = runsRoot;
  }

  /// <summary>The path of the isolated copy of the eval tool's binaries.</summary>
  public string BinDirectory { get; }

  /// <summary>Prepares the account, the binary copy, and the access lists. Requires elevation.
  ///     <para><paramref name="sourceBinDir"/> is the eval tool's own output directory, which the
  ///     account is denied read on when it lives inside the repository.</para></summary>
  /// <param name="sourceBinDir">The directory holding the eval tool's binaries.</param>
  /// <param name="deniedRoots">Directories the account must not read.</param>
  public static BenchJail Prepare(string sourceBinDir, IReadOnlyList<string> deniedRoots)
  {
    ArgumentNullException.ThrowIfNull(deniedRoots);
    if (!IsElevated())
    {
      throw new InvalidOperationException("the bench needs an elevated shell: it creates a low-privilege account and sets access lists");
    }

    string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "eThangBench");
    string binDir = Path.Combine(root, "bin");
    string runsRoot = Path.Combine(root, "runs");
    string password = "Eval-" + Guid.NewGuid().ToString("N")[..20] + "!a1";

    // The account is created once and its password is reset on every run, so the parent always
    // knows the credential it launches with. The password travels in the environment, never in
    // the command line.
    _ = Run(PwshPath,
        ["-NoProfile", "-Command",
         "$pw = ConvertTo-SecureString $env:ETHANG_BENCH_PW -AsPlainText -Force; " +
         "if (Get-LocalUser -Name $env:ETHANG_BENCH_USER -ErrorAction SilentlyContinue) { " +
         "Set-LocalUser -Name $env:ETHANG_BENCH_USER -Password $pw -PasswordNeverExpires $true } " +
         "else { New-LocalUser -Name $env:ETHANG_BENCH_USER -Password $pw -PasswordNeverExpires -AccountNeverExpires | Out-Null }"],
        allowFailure: false,
        environment: new Dictionary<string, string>
        {
          ["ETHANG_BENCH_PW"] = password,
          ["ETHANG_BENCH_USER"] = AccountName,
        });

    CopyDirectory(sourceBinDir, binDir);
    _ = Run("icacls", [binDir, "/grant", $"{AccountName}:(OI)(CI)M"], allowFailure: false);
    _ = Directory.CreateDirectory(runsRoot);
    _ = Run("icacls", [runsRoot, "/inheritance:r", "/grant", "Administrators:(OI)(CI)F", "/grant", "SYSTEM:(OI)(CI)F"], allowFailure: false);

    foreach (string denied in deniedRoots.Where(Directory.Exists))
    {
      _ = Run("icacls", [denied, "/deny", $"{AccountName}:(OI)(CI)F"], allowFailure: false);
    }

    return new BenchJail(password, binDir, runsRoot);
  }

  /// <summary>Creates one run's directory with an access list that admits only administrators,
  ///     the system, and the bench account - so no other run can read it.</summary>
  /// <param name="runId">The run's directory name.</param>
  public string CreateRunDirectory(string runId)
  {
    string runDir = Path.Combine(_runsRoot, runId);
    if (Directory.Exists(runDir))
    {
      Directory.Delete(runDir, recursive: true);
    }

    _ = Directory.CreateDirectory(runDir);
    _ = Run("icacls", [runDir, "/inheritance:r",
        "/grant", "Administrators:(OI)(CI)F",
        "/grant", "SYSTEM:(OI)(CI)F",
        "/grant", $"{AccountName}:(OI)(CI)F"], allowFailure: false);
    return runDir;
  }

  /// <summary>The start information for a child that runs as the bench account.</summary>
  /// <param name="executable">The executable to start, inside the isolated binary copy.</param>
  /// <param name="arguments">The child's arguments.</param>
  /// <param name="workspace">The child's working directory.</param>
  /// <param name="scratch">The child's temporary directory.</param>
  public ProcessStartInfo Child(string executable, IReadOnlyList<string> arguments, string workspace, string scratch)
  {
    ProcessStartInfo start = new(executable)
    {
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      CreateNoWindow = true,
      WorkingDirectory = workspace,
      UserName = AccountName,
      Domain = ".",
      Password = ToSecure(_password),
    };
    foreach (string argument in arguments)
    {
      start.ArgumentList.Add(argument);
    }

    start.Environment["TEMP"] = scratch;
    start.Environment["TMP"] = scratch;
    return start;
  }

  /// <summary>True when the current process runs with administrative rights.</summary>
  private static bool IsElevated()
  {
    using System.Security.Principal.WindowsIdentity identity = System.Security.Principal.WindowsIdentity.GetCurrent();
    System.Security.Principal.WindowsPrincipal principal = new(identity);
    return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
  }

  /// <summary>Runs one command, failing on a non-zero exit unless <paramref name="allowFailure"/>.
  ///     </summary>
  private static string Run(string exe, IReadOnlyList<string> arguments, bool allowFailure,
      IReadOnlyDictionary<string, string>? environment = null)
  {
    ProcessStartInfo start = new(exe)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    foreach (string argument in arguments)
    {
      start.ArgumentList.Add(argument);
    }

    foreach ((string key, string value) in environment ?? new Dictionary<string, string>())
    {
      start.Environment[key] = value;
    }

    using Process process = Process.Start(start) ?? throw new InvalidOperationException($"could not start '{exe}'");
    string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
    process.WaitForExit();
    return process.ExitCode == 0 || allowFailure
        ? output
        : throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
            $"'{exe} {string.Join(' ', arguments)}' failed with exit {process.ExitCode}: {output.Trim()}"));
  }

  /// <summary>Copies the tool's binaries into the isolated directory, replacing what is there.
  ///     </summary>
  private static void CopyDirectory(string source, string target)
  {
    _ = Directory.CreateDirectory(target);
    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
      string destination = Path.Combine(target, Path.GetRelativePath(source, file));
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.Copy(file, destination, overwrite: true);
    }
  }

  /// <summary>The password as the secure string the process start requires.</summary>
  private static SecureString ToSecure(string password)
  {
    SecureString secure = new();
    foreach (char c in password)
    {
      secure.AppendChar(c);
    }

    secure.MakeReadOnly();
    return secure;
  }
}
