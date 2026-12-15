using System.Reflection;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>Compiles a workspace UI and loads the entry the harness asks for a control.
///     </summary>
public static class WorkspaceUiLoader
{
  /// <summary>Compiles one UI and loads it into a fresh collectible context.</summary>
  /// <param name="source">The UI to load.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The loaded UI, or why it could not be shown.</returns>
  public static Result<WorkspaceUiAssembly> Load(WorkspaceUiSource source,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(source);

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(source, ct);
    if (!compiled.IsSuccess)
    {
      return Result.Failure<WorkspaceUiAssembly>(compiled.Error);
    }

    WorkspaceUiLoadContext context = new();
    try
    {
      using MemoryStream image = new(compiled.Value);
      Assembly loaded = context.LoadFromStream(image);
      Result<Type> entry = FindEntry(loaded);
      if (!entry.IsSuccess)
      {
        context.Unload();
        return Result.Failure<WorkspaceUiAssembly>(entry.Error);
      }

      // Named decision (CA2000): the caller owns the loaded UI and disposes it, which is what
      // unloads the context this method created.
#pragma warning disable CA2000 // the caller owns the loaded UI
      return Result.Success(new WorkspaceUiAssembly(context, entry.Value));
#pragma warning restore CA2000
    }
    catch (BadImageFormatException ex)
    {
      context.Unload();
      return Result.Failure<WorkspaceUiAssembly>(new DomainError("UiLoadFailed", ex.Message));
    }
  }

  /// <summary>Finds the one public entry type the UI defines.</summary>
  /// <param name="assembly">The loaded UI.</param>
  /// <returns>The entry type, or why there is not exactly one.</returns>
  private static Result<Type> FindEntry(Assembly assembly)
  {
    Type[] types;
    try
    {
      types = assembly.GetTypes();
    }
    catch (ReflectionTypeLoadException ex)
    {
      string reason = ex.LoaderExceptions.FirstOrDefault(static error => error is not null)?.Message
          ?? ex.Message;
      return Result.Failure<Type>(new DomainError("UiLoadFailed", reason));
    }

    Type[] entries = [.. types.Where(static type =>
        type.IsPublic && !type.IsAbstract && typeof(IWorkspaceUiEntry).IsAssignableFrom(type))];
    return entries.Length switch
    {
      0 => Result.Failure<Type>(new DomainError("UiEntryMissing",
          "the UI has no entry: define a public class implementing IWorkspaceUiEntry.")),
      > 1 => Result.Failure<Type>(new DomainError("UiEntryAmbiguous",
          "the UI defines more than one entry: "
          + string.Join(", ", entries.Select(static type => type.FullName)) + ".")),
      _ => Validate(entries[0]),
    };
  }

  /// <summary>Checks the entry can be created before the tab offers it.</summary>
  /// <param name="entry">The entry type the UI defines.</param>
  /// <returns>The entry type, or why the harness cannot create it.</returns>
  private static Result<Type> Validate(Type entry) =>
      entry.GetConstructor(Type.EmptyTypes) is null
          ? Result.Failure<Type>(new DomainError("UiEntryInvalid",
              $"the UI's entry '{entry.FullName}' needs a public parameterless constructor."))
          : Result.Success(entry);
}
