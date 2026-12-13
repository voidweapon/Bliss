using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Bliss.ProjectRule.Analyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class ETTaskThreadPoolAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(ETTaskThreadPoolAnalyzerRule.Rule);

    public override void Initialize(AnalysisContext context)
    {
        if (!AnalyzerGlobalSetting.EnableAnalyzer)
        {
            return;
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(compilationContext =>
        {
            if (compilationContext.Compilation.AssemblyName != null
                && AnalyzerHelper.IsAssemblyNeedAnalyze(compilationContext.Compilation.AssemblyName, AnalyzeAssembly.All))
            {
                compilationContext.RegisterSyntaxNodeAction(analyzeInvocation, SyntaxKind.InvocationExpression);
            }
        });
    }

    private static void analyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;
        if (invocation.Expression is not MemberAccessExpressionSyntax member
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
            || (method.Name != "SetResult" && method.Name != "SetException")
            || method.ContainingType.Name != "ETTask"
            || method.ContainingType.ContainingNamespace.ToDisplayString() != "ET")
        {
            return;
        }

        AnonymousFunctionExpressionSyntax? callback =
            invocation.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault();
        if (callback?.Parent is not ArgumentSyntax argument
            || argument.Parent?.Parent is not InvocationExpressionSyntax dispatch
            || context.SemanticModel.GetSymbolInfo(dispatch, context.CancellationToken).Symbol is not IMethodSymbol dispatcher
            || !isThreadPoolDispatch(dispatcher))
        {
            return;
        }

        ISymbol? receiver = context.SemanticModel.GetSymbolInfo(member.Expression, context.CancellationToken).Symbol;
        if (receiver is not ILocalSymbol && receiver is not IParameterSymbol)
        {
            return;
        }

        if (receiver.DeclaringSyntaxReferences.Any(reference =>
                reference.SyntaxTree == callback.SyntaxTree && callback.Span.Contains(reference.Span)))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(ETTaskThreadPoolAnalyzerRule.Rule, member.GetLocation()));
    }

    private static bool isThreadPoolDispatch(IMethodSymbol method)
    {
        string typeName = method.ContainingType.ToDisplayString();
        return (typeName == "System.Threading.Tasks.Task" && method.Name == "Run")
            || (typeName == "System.Threading.ThreadPool"
                && (method.Name == "QueueUserWorkItem" || method.Name == "UnsafeQueueUserWorkItem"));
    }
}
