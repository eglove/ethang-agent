namespace eThangAgent.ToolDomain;

public static class ExecGuide
{
  public const string Version = "2.35";

  public const string Text = """
    ## exec — writing C# programs

    **exec is the only tool; everything else is `Tools.*` inside it.** `read`, `edit`, `write`,
    `web_fetch`, `mcp` and the rest are dispatched from inside a program — find them with
    `Tools.Search("what you want to do")`, read one's full contract with `Tools.Describe("<name>")`,
    then call it: `Tools.<name>(new { ... })` or `Tools.Invoke("<name>", new { ... })`.
    `Tools.List()` prints every action name with its parameters.

    `exec` runs a C# program you write. Write the call arguments as a markdown template, literally —
    no JSON escaping: `---` front matter with `title` and `timeoutSeconds` (1..3600), then a fenced
    code block holding the program as-is. Return the result (strings verbatim, other values one-line
    JSON); `Output()` adds intermediate lines; `Console.WriteLine()` is captured too. A nested call
    with no `timeoutSeconds` of its own inherits this call's budget.

        var found = Tools.Search("delete a file");    // matching tools, best first
        var how = Tools.Describe("edit");             // parameters and contract
        var text = Tools.read(new { path = "notes.txt", startLine = 1, endLine = 20 });

    Errors come back IN-BAND as `Error [Code]: ...` strings you read and branch on; only a
    pre-dispatch contract violation the arguments cannot explain throws and kills the program.
    An unknown action's error names `Tools.Search` — search again rather than guessing.

    `Shell(exe, args...)` runs an external command directly (no shell; each argument is passed
    verbatim) and returns `ShellResult` with `ExitCode`, `Stdout`, `Stderr`. `Workspace` is the
    workspace root; a relative path in a raw File.* call resolves at the app's launch directory,
    so build paths with `Path.Combine(Workspace, "...")` or `ResolvePath("...")`.

    `skill_view("exec-guide")` carries the full contract when you need it: errors, Shell, budgets,
    images, edits, workflows, agents, C# rules.
    """;
}
