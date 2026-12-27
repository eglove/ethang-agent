using System.Globalization;
using System.Text;

namespace eThangAgent.Evals;

/// <summary>The names and file handling both suites share.</summary>
internal static class EvalNaming
{
  /// <summary>The execution name: the model under test and the run's UTC start, in characters a
  ///     directory name accepts.</summary>
  /// <param name="model">The model under test.</param>
  public static string ExecutionName(string model)
  {
    StringBuilder name = new(model.Length + 24);
    foreach (char c in model)
    {
      _ = name.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-');
    }

    return name.Append(' ').Append(DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH-mm-ssZ", CultureInfo.InvariantCulture)).ToString();
  }

  /// <summary>Deletes a previous run's eval database, retrying briefly. A file that stays
  ///     locked is reported and the run continues on the existing database.</summary>
  /// <param name="databasePath">The database file to delete.</param>
  public static void DeleteStaleDatabase(string databasePath)
  {
    for (int attempt = 0; attempt < 5; attempt++)
    {
      try
      {
        if (!File.Exists(databasePath))
        {
          return;
        }

        File.Delete(databasePath);
        return;
      }
      catch (IOException) when (attempt < 4)
      {
        Thread.Sleep(400);
      }
      catch (IOException ex)
      {
        Console.Error.WriteLine($"warning: could not delete the previous eval database ({ex.Message}); results may include workspace-scoped state from an earlier run.");
        return;
      }
    }
  }
}
