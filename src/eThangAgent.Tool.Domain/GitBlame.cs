namespace eThangAgent.ToolDomain;

/// <summary>One blamed line: the commit that last touched it, its author, its 1-based line
///     number in the file, and the line's text.</summary>
public sealed record GitBlameLine(string Sha, string ShortSha, string Author, int LineNumber, string Text);

/// <summary>Line-by-line blame for one file.</summary>
public sealed record GitBlame(IReadOnlyList<GitBlameLine> Lines);
