using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Text;
using Avalonia.Controls;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>Compiles a workspace UI's C# source into an assembly the desktop can load.
///     <para>THE REFERENCES ARE THE DESKTOP'S OWN. Every assembly the process has loaded is
///     offered to the compiler, so a UI imports Avalonia, the icon set and the harness's
///     domain seams at the same versions the window is running, and nothing has to be
///     installed in the workspace.</para>
///     <para>ONLY ERRORS STOP A COMPILE. A warning is the author's to read in their editor,
///     not a reason for the tab to refuse to show.</para></summary>
public static class WorkspaceUiCompiler
{
  /// <summary>The name the compiled assembly carries.</summary>
  internal const string AssemblyName = "WorkspaceUi";

  /// <summary>Compiles every C# file under the UI's source directory.</summary>
  /// <param name="source">The UI to compile.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The compiled assembly's bytes, or the compiler's own complaint.</returns>
  public static Result<byte[]> Compile(WorkspaceUiSource source, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(source);

    string[] files = Directory.Exists(source.Directory)
        ? [.. Directory.EnumerateFiles(source.Directory, "*.cs", SearchOption.AllDirectories)
            .Where(file => !IsBuildOutput(source.Directory, file))
            .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase)]
        : [];
    if (files.Length == 0)
    {
      return Result.Failure<byte[]>(new DomainError("UiSourceEmpty",
          "the UI has no C# source: put the entry in .ethang/ui/Main.cs."));
    }

    CSharpParseOptions parse = new(LanguageVersion.Latest);
    IEnumerable<SyntaxTree> trees = files.Select(file => CSharpSyntaxTree.ParseText(
        File.ReadAllText(file, Encoding.UTF8), parse, file, Encoding.UTF8, ct));

    CSharpCompilation compilation = CSharpCompilation.Create(AssemblyName, trees, References(),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug,
            nullableContextOptions: NullableContextOptions.Enable));

    using MemoryStream assembly = new();
    EmitResult emitted = compilation.Emit(assembly, cancellationToken: ct);
    if (!emitted.Success)
    {
      string complaint = string.Join(Environment.NewLine, emitted.Diagnostics
          .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
          .Select(static diagnostic => diagnostic.ToString()));
      return Result.Failure<byte[]>(new DomainError("UiCompileFailed", complaint));
    }

    return Result.Success(assembly.ToArray());
  }

  /// <summary>True when <paramref name="file"/> sits under a <c>bin</c> or <c>obj</c>
  ///     directory of the UI's source directory.
  ///     <para>A BUILD OUTPUT IS NOT THE UI'S SOURCE. A project a UI's author keeps beside it
  ///     writes its own copies of the UI's files into <c>bin</c> and <c>obj</c>, and compiling
  ///     those would put every type in the UI twice.</para></summary>
  /// <param name="directory">The UI's source directory.</param>
  /// <param name="file">One source file found under it.</param>
  /// <returns>True when the file is build output.</returns>
  internal static bool IsBuildOutput(string directory, string file)
  {
    string relative = Path.GetRelativePath(directory, file);
    char[] separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
    return relative.Split(separators)
        .SkipLast(1)
        .Any(static segment => string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Every assembly the process can offer the compiler, each path once.</summary>
  /// <returns>The metadata references.</returns>
  private static List<MetadataReference> References()
  {
    HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
    List<MetadataReference> references = [];

    // THE TWO THE CONTRACT NAMES, offered whether or not this process has touched them yet:
    // a UI cannot be written without them, and a host that loaded neither would otherwise
    // refuse every source for a reason that has nothing to do with the source.
    Assembly[] anchors = [typeof(Control).Assembly, typeof(IWorkspaceUiEntry).Assembly];
    foreach (Assembly assembly in anchors.Concat(AppDomain.CurrentDomain.GetAssemblies()))
    {
      string location = assembly.Location;
      if (assembly.IsDynamic || string.IsNullOrEmpty(location) || !File.Exists(location)
          || !seen.Add(Path.GetFileName(location)))
      {
        continue;
      }

      references.Add(MetadataReference.CreateFromFile(location));
    }

    // THE FRAMEWORK'S OWN SURFACE, for the types nothing in this process has touched yet:
    // a UI that writes a LINQ query or a DateTime needs the assembly that defines it.
    if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string platform)
    {
      foreach (string location in platform.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
      {
        Add(references, seen, location);
      }
    }

    // EVERY ASSEMBLY THE APP SHIPS, not only the ones this process happens to have loaded:
    // a UI that wants the editor or the grid must compile before the view that uses them has
    // ever been opened.
    foreach (string location in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
    {
      Add(references, seen, location);
    }

    return references;
  }

  /// <summary>Offers one file to the compiler, each path once, and only when it carries CLI
  ///     metadata.
  ///     <para>THE FILE IS INSPECTED BEFORE IT IS OFFERED, whichever list named it. A native
  ///     library the host lists as a trusted platform assembly - a publish folder with no
  ///     dependency manifest beside the host puts every DLL there into that list - is a PE
  ///     image with no CLI metadata, and handing one to the compiler fails the whole compile
  ///     with CS0009 rather than dropping the file.</para>
  ///     </summary>
  /// <param name="references">The references gathered so far.</param>
  /// <param name="seen">The file names already offered.</param>
  /// <param name="location">The file to offer.</param>
  private static void Add(List<MetadataReference> references, HashSet<string> seen, string location)
  {
    if (seen.Add(Path.GetFileName(location)) && TryReference(location) is { } reference)
    {
      references.Add(reference);
    }
  }

  /// <summary>Reads one file as a metadata reference, or null when it is not a managed
  ///     assembly.
  ///     <para>THE FILE IS INSPECTED BEFORE IT IS OFFERED. A native library beside the app -
  ///     a Skia build, a SQLite build - is a PE image with no CLI metadata, and handing one to
  ///     the compiler fails the whole compile with CS0009 rather than dropping the file.</para>
  ///     </summary>
  /// <param name="location">The file to read.</param>
  /// <returns>The reference, or null.</returns>
  internal static PortableExecutableReference? TryReference(string location)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(location);

    try
    {
      using FileStream stream = File.OpenRead(location);
      using PEReader reader = new(stream);
      return reader.HasMetadata ? MetadataReference.CreateFromFile(location) : null;
    }
    catch (BadImageFormatException)
    {
      // Not a PE image at all: nothing the compiler can reference.
      return null;
    }
    catch (IOException)
    {
      // A file the process cannot read is not a reference it can offer.
      return null;
    }
    catch (UnauthorizedAccessException)
    {
      // As above.
      return null;
    }
  }
}
