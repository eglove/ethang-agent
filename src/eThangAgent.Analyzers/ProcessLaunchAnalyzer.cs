using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace eThangAgent.Analyzers;

/// <summary>Two process launches that are never right: a shell intermediary named as a literal
///     executable, and a query for the conversation hosts by image name. Both read the semantic
///     model, so a constant handed to Process.Start, to a ProcessStartInfo constructor or to its
///     FileName initializer is caught wherever it is written.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProcessLaunchAnalyzer : DiagnosticAnalyzer
{
  /// <summary>A process started through a shell intermediary.</summary>
  public const string ShellIntermediaryId = "ETA0003";

  /// <summary>A query for the conversation hosts by image name.</summary>
  public const string ChildHostKillId = "ETA0004";

  private const string ChildHostImage = "eThangAgent.ChildHost";

  private const string ProcessType = "System.Diagnostics.Process";

  private const string StartInfoType = "System.Diagnostics.ProcessStartInfo";

  private static readonly string[] Shells = ["powershell", "pwsh", "cmd", "sh", "bash", "zsh", "dash"];

  private static readonly DiagnosticDescriptor ShellIntermediary = new(
      ShellIntermediaryId,
      "Process started through a shell intermediary",
      "'{0}' starts a shell. Spawn the executable directly with its arguments, with no shell "
      + "intermediary between the harness and the process.",
      "Security",
      DiagnosticSeverity.Error,
      isEnabledByDefault: true,
      description: "External processes are spawned directly with native .NET process APIs. A shell "
      + "intermediary re-parses the arguments and is the one place a command string can escape the "
      + "workspace confinement and the grant check.");

  private static readonly DiagnosticDescriptor ChildHostKill = new(
      ChildHostKillId,
      "Conversation hosts queried by image name",
      "'GetProcessesByName(\"" + ChildHostImage + "\")' reaches every live session on the machine. "
      + "A conversation host is a running agent, so it is never killed by image name.",
      "Reliability",
      DiagnosticSeverity.Error,
      isEnabledByDefault: true,
      description: "Every agent session runs in its own eThangAgent.ChildHost process. Killing by "
      + "image name takes the user's sessions, other agents' sessions and the caller's own.");

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [ShellIntermediary, ChildHostKill];

  public override void Initialize(AnalysisContext context)
  {
    if (context is null)
    {
      throw new ArgumentNullException(nameof(context));
    }

    context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
    context.EnableConcurrentExecution();
    context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    context.RegisterSyntaxNodeAction(AnalyzeCreation, SyntaxKind.ObjectCreationExpression);
    context.RegisterSyntaxNodeAction(AnalyzeCreation, SyntaxKind.ImplicitObjectCreationExpression);
  }

  private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
  {
    InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;
    if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
        || method.ContainingType?.ToDisplayString() != ProcessType)
    {
      return;
    }

    if (method.Name == "GetProcessesByName")
    {
      ReportChildHostQuery(context, invocation);
    }
    else if (method.Name == "Start")
    {
      ReportShellStart(context, invocation);
    }
  }

  private static void ReportChildHostQuery(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax invocation)
  {
    if (invocation.ArgumentList.Arguments.Count > 0
        && ConstantString(invocation.ArgumentList.Arguments[0].Expression, context) is { } image
        && image.Equals(ChildHostImage, StringComparison.OrdinalIgnoreCase))
    {
      context.ReportDiagnostic(Diagnostic.Create(ChildHostKill, invocation.GetLocation()));
    }
  }

  private static void ReportShellStart(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax invocation)
  {
    if (invocation.ArgumentList.Arguments.Count > 0
        && ConstantString(invocation.ArgumentList.Arguments[0].Expression, context) is { } executable
        && IsShell(executable))
    {
      context.ReportDiagnostic(Diagnostic.Create(ShellIntermediary, invocation.GetLocation(), executable));
    }
  }

  private static void AnalyzeCreation(SyntaxNodeAnalysisContext context)
  {
    if (context.SemanticModel.GetTypeInfo(context.Node, context.CancellationToken).Type?.ToDisplayString()
        != StartInfoType)
    {
      return;
    }

    (ArgumentListSyntax? arguments, InitializerExpressionSyntax? initializer) = CreationParts(context.Node);
    ReportShellStartInfo(context, arguments, initializer);
  }

  private static (ArgumentListSyntax? Arguments, InitializerExpressionSyntax? Initializer) CreationParts(SyntaxNode node)
  {
    return node switch
    {
      ObjectCreationExpressionSyntax explicitCreation => (explicitCreation.ArgumentList, explicitCreation.Initializer),
      ImplicitObjectCreationExpressionSyntax implicitCreation => (implicitCreation.ArgumentList, implicitCreation.Initializer),
      _ => (null, null),
    };
  }

  private static void ReportShellStartInfo(SyntaxNodeAnalysisContext context, ArgumentListSyntax? arguments,
      InitializerExpressionSyntax? initializer)
  {
    if (arguments is { Arguments.Count: > 0 }
        && ConstantString(arguments.Arguments[0].Expression, context) is { } fileName
        && IsShell(fileName))
    {
      context.ReportDiagnostic(Diagnostic.Create(ShellIntermediary, context.Node.GetLocation(), fileName));
      return;
    }

    if (initializer is null)
    {
      return;
    }

    foreach (AssignmentExpressionSyntax assignment in initializer.Expressions.OfType<AssignmentExpressionSyntax>())
    {
      if (assignment.Left is IdentifierNameSyntax { Identifier.ValueText: "FileName" }
          && ConstantString(assignment.Right, context) is { } assigned
          && IsShell(assigned))
      {
        context.ReportDiagnostic(Diagnostic.Create(ShellIntermediary, assignment.GetLocation(), assigned));
      }
    }
  }

  /// <summary>The compile-time string value of <paramref name="expression"/>, or null when it is
  ///     not a constant string.</summary>
  private static string? ConstantString(ExpressionSyntax expression, SyntaxNodeAnalysisContext context)
  {
    Optional<object?> constant = context.SemanticModel.GetConstantValue(expression, context.CancellationToken);
    return constant is { HasValue: true, Value: string text } ? text : null;
  }

  /// <summary>Whether the executable names a shell: the file name, without a directory or an
  ///     .exe suffix, is one of the shells.</summary>
  private static bool IsShell(string executable)
  {
    string name = executable.Trim().Trim('"');
    int separator = name.LastIndexOfAny(['\\', '/']);
    if (separator >= 0)
    {
      name = name.Substring(separator + 1);
    }

    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
    {
      name = name.Substring(0, name.Length - 4);
    }

    return Shells.Contains(name, StringComparer.OrdinalIgnoreCase);
  }
}
