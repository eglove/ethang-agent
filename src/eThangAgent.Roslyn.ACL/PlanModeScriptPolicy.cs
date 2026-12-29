using System.Collections.Immutable;
using eThangAgent.CapabilityDomain;
using eThangAgent.ToolDomain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace eThangAgent.Roslyn.ACL;

/// <summary>The plan-mode script gate: while the session is in plan mode, an exec program
///     that names a mutating System.IO file or directory API, a file-writing stream type, or
///     System.Diagnostics.Process is refused at compile with a line-located diagnostic. The
///     walk is syntactic over the same Compilation validation already builds, so it loads no
///     assembly and costs no extra compile.</summary>
public static class PlanModeScriptPolicy
{
  /// <summary>The stable code every plan-mode script violation carries.</summary>
  public const string ErrorCode = PlanModePolicy.ScriptErrorCode;

  /// <summary>The blocked members per framework type.</summary>
  private static readonly ImmutableDictionary<string, ImmutableHashSet<string>> BlockedMembers =
      ImmutableDictionary.CreateRange(StringComparer.Ordinal,
          new Dictionary<string, ImmutableHashSet<string>>(StringComparer.Ordinal)
          {
            ["File"] = Set("WriteAllText", "WriteAllBytes", "WriteAllLines",
                "WriteAllTextAsync", "WriteAllBytesAsync", "WriteAllLinesAsync",
                "AppendAllText", "AppendAllLines", "AppendText",
                "AppendAllTextAsync", "AppendAllLinesAsync",
                "Create", "CreateText", "Delete", "Move", "Copy", "Replace",
                "Open", "OpenWrite", "OpenWriteAsync", "OpenAsync",
                "Encrypt", "Decrypt", "SetAttributes",
                "SetCreationTime", "SetCreationTimeUtc",
                "SetLastAccessTime", "SetLastAccessTimeUtc",
                "SetLastWriteTime", "SetLastWriteTimeUtc"),
            ["Directory"] = Set("CreateDirectory", "Delete", "Move",
                "SetCreationTime", "SetCreationTimeUtc",
                "SetLastAccessTime", "SetLastAccessTimeUtc",
                "SetLastWriteTime", "SetLastWriteTimeUtc", "SetCurrentDirectory"),
            ["FileInfo"] = Set("Delete", "CopyTo", "MoveTo", "Create", "CreateText",
                "AppendText", "Replace", "Encrypt", "Decrypt", "Open", "OpenWrite"),
            ["DirectoryInfo"] = Set("Create", "CreateSubdirectory", "Delete", "MoveTo"),
            ["ZipFile"] = Set("CreateFromDirectory", "ExtractToDirectory"),
          });

  /// <summary>The type names whose use is blocked outright: file-writing streams, the process
  ///     surface, and the file types blocked by member.</summary>
  private static readonly ImmutableHashSet<string> BlockedTypeNames =
      ImmutableHashSet.Create(StringComparer.Ordinal, "File", "Directory", "FileInfo",
          "DirectoryInfo", "ZipFile", "Process", "ProcessStartInfo",
          "FileStream", "StreamWriter", "BinaryWriter");

  /// <summary>Every plan-mode script violation in <paramref name="compilation"/>, in source
  ///     order. Empty means the program shows no blocked call and the gate is silent.</summary>
  public static IReadOnlyList<ExecParseError> Analyze(Compilation compilation, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(compilation);
    List<ExecParseError> violations = [];
    foreach (SyntaxTree tree in compilation.SyntaxTrees)
    {
      ct.ThrowIfCancellationRequested();
      SyntaxNode root = tree.GetRoot(ct);
      foreach (SyntaxNode node in root.DescendantNodes())
      {
        if (Describe(node) is { } message)
        {
          violations.Add(At(node, message));
        }
      }
    }

    return violations;
  }

  private static string? Describe(SyntaxNode node) => node switch
  {
    UsingDirectiveSyntax directive => DescribeUsing(directive),
    ObjectCreationExpressionSyntax creation => DescribeCreation(creation),
    MemberAccessExpressionSyntax access => DescribeMember(access),
    _ => null,
  };

  private static string? DescribeUsing(UsingDirectiveSyntax directive) =>
      directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
      && directive.Name is { } name
      && SimpleName(name) is { } type
      && BlockedTypeNames.Contains(type)
          ? Refusal("using static " + type)
          : null;

  private static string? DescribeCreation(ObjectCreationExpressionSyntax creation) =>
      SimpleName(creation.Type) is { } type && BlockedTypeNames.Contains(type)
          ? Refusal("new " + type)
          : null;

  private static string? DescribeMember(MemberAccessExpressionSyntax access) =>
      RightmostName(access.Expression) is { } receiver
      && IsBlockedMember(receiver, access.Name.Identifier.Text)
          ? Refusal(receiver + "." + access.Name.Identifier.Text)
          : null;

  private static bool IsBlockedMember(string receiver, string member) =>
      (BlockedMembers.TryGetValue(receiver, out ImmutableHashSet<string>? members)
          && members.Contains(member))
      || string.Equals(receiver, "Process", StringComparison.Ordinal);

  private static string Refusal(string what) =>
      $"Error [{ErrorCode}]: this session is in plan mode - '{what}' can change files or start processes and is blocked; explore with the read-only tools and present the plan until the user exits plan mode.";

  private static string? SimpleName(TypeSyntax type) => type switch
  {
    IdentifierNameSyntax identifier => identifier.Identifier.Text,
    QualifiedNameSyntax qualified => SimpleName(qualified.Right),
    AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
    GenericNameSyntax generic => generic.Identifier.Text,
    _ => null,
  };

  private static string? SimpleName(NameSyntax name) => name switch
  {
    IdentifierNameSyntax identifier => identifier.Identifier.Text,
    QualifiedNameSyntax qualified => SimpleName(qualified.Right),
    AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
    GenericNameSyntax generic => generic.Identifier.Text,
    _ => null,
  };

  private static string? RightmostName(ExpressionSyntax expression) => expression switch
  {
    IdentifierNameSyntax identifier => identifier.Identifier.Text,
    MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
    AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
    _ => null,
  };

  private static ExecParseError At(SyntaxNode node, string message)
  {
    FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
    return new ExecParseError(
        span.StartLinePosition.Line + 1,
        span.StartLinePosition.Character + 1,
        message);
  }

  private static ImmutableHashSet<string> Set(params string[] names) =>
      ImmutableHashSet.Create(StringComparer.Ordinal, names);
}
