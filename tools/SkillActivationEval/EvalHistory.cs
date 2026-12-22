using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SkillActivationEval;

/// <summary>The eval's score history: one row per run, in a database that OUTLIVES the run.
///     The run's own app database is deleted at the start of every run on purpose, so the
///     history lives beside it instead.
///     <para>THE PROMPT SET'S CONTENT HASH IS PART OF THE COMPARISON: a score is only
///     compared with a run that measured the same prompts, because a prompt change moves the
///     number without the harness changing at all.</para></summary>
internal static class EvalHistory
{
  private const string HistoryFileName = "skill-activation-eval-history.db";

  /// <summary>One recorded run's score.</summary>
  /// <param name="RunAt">When the run finished.</param>
  /// <param name="Model">The model under test.</param>
  /// <param name="Correct">Rows that matched their expectation.</param>
  /// <param name="Total">Rows scored.</param>
  internal sealed record Score(string RunAt, string Model, int Correct, int Total)
  {
    /// <summary>Percent correct, rounded to one decimal.</summary>
    public double Percent => Total == 0 ? 0 : Math.Round(100.0 * Correct / Total, 1);
  }

  /// <summary>The prompt set's content fingerprint: a hash of the prompts file, so a run
  ///     whose prompts changed is never compared with one whose prompts did not.</summary>
  /// <param name="promptsPath">The prompts file the run read.</param>
  internal static string PromptSetFingerprint(string promptsPath)
  {
    byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(promptsPath)));
    return Convert.ToHexString(hash)[..16];
  }

  /// <summary>Records this run's score and returns the previous score for the same model
  ///     and prompt set, or null when this is the first run of that pair.</summary>
  /// <param name="model">The model under test.</param>
  /// <param name="fingerprint">The prompt set's fingerprint.</param>
  /// <param name="correct">Rows that matched their expectation.</param>
  /// <param name="total">Rows scored.</param>
  internal static Score? RecordAndCompare(string model, string fingerprint, int correct, int total)
  {
    string path = Path.Combine(AppContext.BaseDirectory, HistoryFileName);
    using SqliteConnection connection = new($"Data Source={path}");
    connection.Open();
    Execute(connection, "CREATE TABLE IF NOT EXISTS eval_run (id INTEGER PRIMARY KEY AUTOINCREMENT, run_at TEXT NOT NULL, model TEXT NOT NULL, prompt_set TEXT NOT NULL, correct INTEGER NOT NULL, total INTEGER NOT NULL);");
    Score? previous = Previous(connection, model, fingerprint);
    using SqliteCommand insert = connection.CreateCommand();
    insert.CommandText = "INSERT INTO eval_run (run_at, model, prompt_set, correct, total) VALUES ($run_at, $model, $prompt_set, $correct, $total);";
    _ = insert.Parameters.AddWithValue("$run_at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
    _ = insert.Parameters.AddWithValue("$model", model);
    _ = insert.Parameters.AddWithValue("$prompt_set", fingerprint);
    _ = insert.Parameters.AddWithValue("$correct", correct);
    _ = insert.Parameters.AddWithValue("$total", total);
    _ = insert.ExecuteNonQuery();
    return previous;
  }

  private static Score? Previous(SqliteConnection connection, string model, string fingerprint)
  {
    using SqliteCommand select = connection.CreateCommand();
    select.CommandText = "SELECT run_at, model, correct, total FROM eval_run WHERE model = $model AND prompt_set = $prompt_set ORDER BY id DESC LIMIT 1;";
    _ = select.Parameters.AddWithValue("$model", model);
    _ = select.Parameters.AddWithValue("$prompt_set", fingerprint);
    using SqliteDataReader reader = select.ExecuteReader();
    return reader.Read()
        ? new Score(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3))
        : null;
  }

  private static void Execute(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // the statement is this file's own DDL, never a caller's text
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }
}
