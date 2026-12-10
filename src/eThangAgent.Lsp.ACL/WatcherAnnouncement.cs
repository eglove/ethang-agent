namespace eThangAgent.Lsp.ACL;

/// <summary>One watcher announcement on the daemon pipe (issue #362): the #351 wire shape.
/// Paths are slash-separated workspace-relative, sorted; generation is +1 per changing
/// pass; the timestamp is ISO-8601 UTC.</summary>
public sealed record WatcherAnnouncement(
    string WorkspaceId,
    IReadOnlyList<string> Paths,
    IReadOnlyList<string> DeletedPaths,
    long Generation,
    DateTimeOffset UtcTimestamp)
{
  /// <summary>The method a watcher announcement travels as.</summary>
  public const string MethodName = "watcher.announce";
}
