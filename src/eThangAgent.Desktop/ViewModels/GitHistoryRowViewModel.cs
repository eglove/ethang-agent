using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One commit as a row of the history list: its subject, who wrote it, and when.</summary>
internal sealed partial class GitHistoryRowViewModel : ObservableObject
{
  public GitHistoryRowViewModel(GitHistoryEntry entry, DateTimeOffset now)
  {
    ArgumentNullException.ThrowIfNull(entry);
    Sha = entry.Sha;
    ShortSha = entry.ShortSha;
    Subject = entry.Subject;
    Author = entry.Author;
    IsMerge = entry.IsMerge;
    WhenDisplay = RelativeTime(entry.When, now);
  }

  /// <summary>The commit's full hash, which is what a patch request names.</summary>
  public string Sha { get; }

  /// <summary>The abbreviated hash the row shows.</summary>
  public string ShortSha { get; }

  /// <summary>The commit's subject line.</summary>
  public string Subject { get; }

  /// <summary>The author's name.</summary>
  public string Author { get; }

  /// <summary>True for a commit with more than one parent.</summary>
  public bool IsMerge { get; }

  /// <summary>When the commit was written, as a person reads it: 'just now', '12 minutes ago',
  ///     '3 days ago', or the date once it is older than a month.</summary>
  public string WhenDisplay { get; }

  /// <summary>True while this commit is the one the middle column is showing.</summary>
  [ObservableProperty]
  public partial bool IsSelected { get; set; }

  /// <summary>The relative time a commit is shown with.</summary>
  /// <param name="when">When the commit was written.</param>
  /// <param name="now">The moment it is being read at.</param>
  internal static string RelativeTime(DateTimeOffset when, DateTimeOffset now)
  {
    TimeSpan age = now - when;
    return age switch
    {
      { TotalMinutes: < 1 } => "just now",
      { TotalHours: < 1 } => string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalMinutes} minutes ago"),
      { TotalDays: < 1 } => string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalHours} hours ago"),
      { TotalDays: < 30 } => string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalDays} days ago"),
      _ => when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };
  }
}
