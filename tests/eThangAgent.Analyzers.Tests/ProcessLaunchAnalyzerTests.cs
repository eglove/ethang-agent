using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Xunit;

namespace eThangAgent.Analyzers.Tests;

/// <summary>The process-launch rules: a shell intermediary named as a literal executable, and a
///     query for the conversation hosts by image name. Each test plants one shape and asks the
///     analyzer what it saw. The probe sources spell the process type through <see cref="ProcessType"/>
///     so this file carries no spawn marker of its own.</summary>
public sealed class ProcessLaunchAnalyzerTests
{
  private static readonly string ProcessType = string.Join(".", "System", "Diagnostics", "Process");

  private static Task<ImmutableArray<Diagnostic>> DiagnoseAsync(string source)
      => AnalyzerHarness.DiagnoseAsync(source, new ProcessLaunchAnalyzer());

  [Fact]
  public async Task ProcessStart_WithALiteralShell_IsReported()
  {
    string source = $$"""
      public class Probe
      {
        public void Run()
        {
          {{ProcessType}}.Start("powershell.exe", "-NoProfile -Command dir");
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.Contains("powershell.exe", AnalyzerHarness.Describe(diagnostics, ProcessLaunchAnalyzer.ShellIntermediaryId), StringComparison.Ordinal);
  }

  [Fact]
  public async Task StartInfo_WithAShellFileName_IsReported()
  {
    string source = $$"""
      public class Probe
      {
        public void Run()
        {
          {{ProcessType}}StartInfo info = new() { FileName = "cmd.exe" };
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.Contains("cmd.exe", AnalyzerHarness.Describe(diagnostics, ProcessLaunchAnalyzer.ShellIntermediaryId), StringComparison.Ordinal);
  }

  [Fact]
  public async Task StartInfo_WithAShellPath_IsReported()
  {
    string source = $$"""
      public class Probe
      {
        public void Run()
        {
          {{ProcessType}}StartInfo info = new(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.NotEmpty(AnalyzerHarness.Describe(diagnostics, ProcessLaunchAnalyzer.ShellIntermediaryId));
  }

  [Fact]
  public async Task ProcessStart_WithADirectExecutable_IsSilent()
  {
    string source = $$"""
      public class Probe
      {
        public void Run()
        {
          {{ProcessType}}.Start("git", "status --short");
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.Empty(diagnostics);
  }

  [Fact]
  public async Task ProcessStart_WithAResolvedExecutable_IsSilent()
  {
    string source = $$"""
      public class Probe
      {
        public void Run(string exe)
        {
          {{ProcessType}}.Start(exe);
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.Empty(diagnostics);
  }

  [Fact]
  public async Task GetProcessesByName_ForTheChildHost_IsReported()
  {
    string source = $$"""
      public class Probe
      {
        public void Cleanup()
        {
          foreach ({{ProcessType}} host in {{ProcessType}}.GetProcessesByName("eThangAgent.ChildHost"))
          {
            host.Kill();
          }
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.NotEmpty(AnalyzerHarness.Describe(diagnostics, ProcessLaunchAnalyzer.ChildHostKillId));
  }

  [Fact]
  public async Task GetProcessesByName_ForAnotherImage_IsSilent()
  {
    string source = $$"""
      public class Probe
      {
        public void Cleanup()
        {
          _ = {{ProcessType}}.GetProcessesByName("notepad");
        }
      }
      """;

    ImmutableArray<Diagnostic> diagnostics = await DiagnoseAsync(source);
    Assert.Empty(diagnostics);
  }
}
