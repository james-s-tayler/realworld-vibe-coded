using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Server.Analyzers.MediatR
{
  /// <summary>
  /// Requires verification workloads to use the production service composition
  /// instead of constructing an independent ServiceCollection container.
  /// </summary>
  [DiagnosticAnalyzer(LanguageNames.CSharp)]
  public sealed class ProductionServiceContainerAnalyzer : DiagnosticAnalyzer
  {
    public const string DiagnosticId = "SRV023";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Use the production service composition",
        "Do not construct an independent service container in {0}; call the production composition root and override only explicit test infrastructure",
        "Verification Integrity",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A hand-built ServiceCollection can drift from the production DI container. Verification workloads must use the production composition root and replace only declared test infrastructure.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
      context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
      context.EnableConcurrentExecution();
      context.RegisterSyntaxNodeAction(AnalyzeObjectCreation, SyntaxKind.ObjectCreationExpression);
    }

    private static void AnalyzeObjectCreation(SyntaxNodeAnalysisContext context)
    {
      var creation = (ObjectCreationExpressionSyntax)context.Node;
      var type = context.SemanticModel.GetTypeInfo(creation.Type).Type;
      if (type is not INamedTypeSymbol namedType ||
          namedType.Name != "ServiceCollection" ||
          namedType.ContainingNamespace?.ToDisplayString() != "Microsoft.Extensions.DependencyInjection")
      {
        return;
      }

      var filePath = context.Node.SyntaxTree.FilePath.Replace('\\', '/');
      if (filePath.EndsWith("/Server.Analyzers/", System.StringComparison.Ordinal) ||
          filePath.IndexOf("/tests/", System.StringComparison.Ordinal) >= 0 ||
          filePath.IndexOf("/Test/", System.StringComparison.Ordinal) >= 0 ||
          filePath.IndexOf("/formal/", System.StringComparison.Ordinal) >= 0)
      {
        return;
      }

      var containingType = context.SemanticModel.GetEnclosingSymbol(creation.SpanStart) as INamedTypeSymbol;
      var containingNamespace = containingType?.ContainingNamespace?.ToDisplayString() ?? string.Empty;
      if (containingNamespace.IndexOf("DevOnly", System.StringComparison.Ordinal) >= 0)
      {
        return;
      }

      context.ReportDiagnostic(Diagnostic.Create(
          Rule,
          creation.GetLocation(),
          containingType?.Name ?? "the composition root"));
    }
  }
}
