using System;
using System.Linq;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Bliss.ProjectRule.Analyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
/// <summary>检查实体树访问约束与拥有约束。</summary>
public class TreeAccessConstraintAnalyzer : DiagnosticAnalyzer
{
    [Flags]
    private enum ETreeAccess
    {
        Read = 1,
        Mutate = 2
    }

    private const string PARENT_ACCESS = "Bliss.Core.ParentAccessAttribute";
    private const string CHILDREN_ACCESS = "Bliss.Core.ChildrenAccessAttribute";
    private const string COMPONENT_ACCESS = "Bliss.Core.ComponentAccessAttribute";
    private const string SCENE_ACCESS = "Bliss.Core.SceneContextAccessAttribute";
    private const string SUBCLASS_OF = "Bliss.Base.SubClassOf";

    private readonly Action<ITypeSymbol, string, string, Location, string>? _observeAccess;

    /// <summary>Creates the compiler analyzer without collecting audit observations.</summary>
    public TreeAccessConstraintAnalyzer() { }

    /// <summary>Creates an audit collector. The callback receives the receiver, attribute name, operation,
    /// source location and decision (open, covered, denied, or an unresolved reason).</summary>
    public TreeAccessConstraintAnalyzer(Action<ITypeSymbol, string, string, Location, string> observeAccess)
    {
        _observeAccess = observeAccess;
    }

    /// <summary>Identifies the access attributes supported by the analyzer, excluding ownership attributes.</summary>
    public static bool IsAccessAttribute(INamedTypeSymbol? attribute) =>
        attribute?.ToDisplayString() is PARENT_ACCESS or CHILDREN_ACCESS or COMPONENT_ACCESS or SCENE_ACCESS;

    /// <summary>获取访问约束与拥有约束的诊断规则。</summary>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(TreeAccessConstraintAnalyzerRule.Rule, OwnershipConstraintAnalyzerRule.Rule);

    /// <summary>注册树访问约束和拥有约束的语法节点分析。</summary>
    /// <param name="context">Roslyn 编译分析上下文。</param>
    public override void Initialize(AnalysisContext context)
    {
        if (_observeAccess == null && !AnalyzerGlobalSetting.EnableAnalyzer)
        {
            return;
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        if (_observeAccess == null)
        {
            context.EnableConcurrentExecution();
        }
        context.RegisterCompilationStartAction(compilationContext =>
        {
            if (_observeAccess != null || (compilationContext.Compilation.AssemblyName != null
                && AnalyzerHelper.IsAssemblyNeedAnalyze(compilationContext.Compilation.AssemblyName, AnalyzeAssembly.All)))
            {
                compilationContext.RegisterSyntaxNodeAction(analyzeMemberAccess,
                    SyntaxKind.SimpleMemberAccessExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeMemberBinding,
                    SyntaxKind.MemberBindingExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzePropertyPattern,
                    SyntaxKind.RecursivePattern);
                compilationContext.RegisterSyntaxNodeAction(analyzeInvocation,
                    SyntaxKind.InvocationExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.SimpleAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.AddAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.SubtractAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.MultiplyAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.DivideAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.ModuloAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.AndAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.ExclusiveOrAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.OrAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.LeftShiftAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.RightShiftAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeAssignment,
                    SyntaxKind.CoalesceAssignmentExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeIncrement,
                    SyntaxKind.PreIncrementExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeIncrement,
                    SyntaxKind.PreDecrementExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeIncrement,
                    SyntaxKind.PostIncrementExpression);
                compilationContext.RegisterSyntaxNodeAction(analyzeIncrement,
                    SyntaxKind.PostDecrementExpression);
            }
        });
    }

    private void analyzeMemberAccess(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not MemberAccessExpressionSyntax memberAccess
            || context.SemanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol is not IPropertySymbol property)
        {
            return;
        }

        if (isInsideNameOf(memberAccess))
        {
            return;
        }

        if (isAssignmentTarget(memberAccess))
        {
            return;
        }

        if (isIncrementOperand(memberAccess))
        {
            return;
        }

        string? relationship = getRelationship(property, memberAccess, context.SemanticModel, context.CancellationToken,
            out ETreeAccess access, out ITypeSymbol receiver);
        if (relationship == null)
        {
            return;
        }

        analyzeAccess(context, receiver, relationship, access, memberAccess.GetLocation());
    }

    private void analyzeMemberBinding(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not MemberBindingExpressionSyntax binding
            || context.SemanticModel.GetSymbolInfo(binding, context.CancellationToken).Symbol is not IPropertySymbol property)
        {
            return;
        }

        AssignmentExpressionSyntax? conditionalAssignment = binding.Ancestors()
            .OfType<AssignmentExpressionSyntax>()
            .FirstOrDefault(assignment =>
                assignment.Left is ConditionalAccessExpressionSyntax conditionalAccess
                && conditionalAccess.DescendantNodesAndSelf().Contains(binding));
        if (conditionalAssignment != null)
        {
            return;
        }

        if (isIncrementOperand(binding))
        {
            return;
        }

        if (isInsideNameOf(binding))
        {
            return;
        }

        string? relationship = getRelationship(property, binding, context.SemanticModel, context.CancellationToken,
            out ETreeAccess access, out _);
        if (relationship == null)
        {
            return;
        }

        ITypeSymbol? receiver = getConditionalAccessReceiver(binding, context.SemanticModel, context.CancellationToken);
        if (receiver == null)
        {
            return;
        }

        analyzeAccess(context, receiver, relationship, access, binding.GetLocation());
    }

    private void analyzePropertyPattern(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not RecursivePatternSyntax recursivePattern
            || recursivePattern.PropertyPatternClause == null)
        {
            return;
        }

        ITypeSymbol? receiver = recursivePattern.Type != null
            ? context.SemanticModel.GetTypeInfo(recursivePattern.Type, context.CancellationToken).Type
            : context.SemanticModel.GetTypeInfo(recursivePattern, context.CancellationToken).Type;
        if (receiver == null)
        {
            return;
        }

        foreach (SubpatternSyntax subpattern in recursivePattern.PropertyPatternClause.Subpatterns)
        {
            if (subpattern.NameColon == null
                || context.SemanticModel.GetSymbolInfo(
                    subpattern.NameColon.Name, context.CancellationToken).Symbol is not IPropertySymbol property)
            {
                continue;
            }

            string? relationship = getPropertyRelationship(property, receiver);
            if (relationship != null)
            {
                ETreeAccess access = property.Name == "Children" || property.Name == "Components"
                    ? ETreeAccess.Mutate
                    : ETreeAccess.Read;
                analyzeAccess(context, receiver, relationship, access,
                    subpattern.NameColon.Name.GetLocation());
            }
        }
    }

    private static bool isAssignmentTarget(MemberAccessExpressionSyntax memberAccess)
    {
        SyntaxNode current = memberAccess;
        while (current.Parent is ParenthesizedExpressionSyntax
            or TupleExpressionSyntax
            || (current.Parent is ArgumentSyntax argument && argument.Parent is TupleExpressionSyntax))
        {
            current = current.Parent;
        }

        return current.Parent is AssignmentExpressionSyntax assignment
            && assignment.Left == current;
    }

    private static ITypeSymbol? getConditionalAccessReceiver(MemberBindingExpressionSyntax binding,
        SemanticModel semanticModel, System.Threading.CancellationToken cancellationToken)
    {
        SyntaxNode child = binding;
        for (SyntaxNode? parent = binding.Parent; parent != null; child = parent, parent = parent.Parent)
        {
            if (parent is ConditionalAccessExpressionSyntax conditionalAccess
                && conditionalAccess.WhenNotNull == child)
            {
                return semanticModel.GetTypeInfo(conditionalAccess.Expression, cancellationToken).Type;
            }
        }

        return null;
    }

    private void analyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not InvocationExpressionSyntax invocation
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
            || (invocation.Expression is not MemberAccessExpressionSyntax
                && invocation.Expression is not MemberBindingExpressionSyntax
                && invocation.Expression is not IdentifierNameSyntax))
        {
            return;
        }

        if (_observeAccess != null)
        {
            observeReflection(context, method, invocation);
        }

        if (analyzeStaticSceneAnchor(context, method, invocation))
        {
            return;
        }

        IMethodSymbol helperMethod = method.ReducedFrom ?? method;
        if (isLevelGameWorldComponentHelper(helperMethod))
        {
            ITypeSymbol? anchorType = getSceneEntityHelperAnchor(context, method, helperMethod, invocation);
            if (anchorType != null)
            {
                analyzeAccess(context, anchorType, SCENE_ACCESS, ETreeAccess.Read,
                    invocation.Expression.GetLocation());
            }
            return;
        }

        if (isSceneEntityHelper(helperMethod))
        {
            ITypeSymbol? anchorType = getSceneEntityHelperAnchor(context, method, helperMethod, invocation);
            if (anchorType != null)
            {
                analyzeAccess(context, anchorType, SCENE_ACCESS, ETreeAccess.Read, invocation.Expression.GetLocation());
            }
            return;
        }

        ITypeSymbol? receiver = null;
        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            receiver = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
        }
        else if (invocation.Expression is MemberBindingExpressionSyntax binding)
        {
            receiver = getConditionalAccessReceiver(binding, context.SemanticModel, context.CancellationToken);
        }
        else if (invocation.Expression is IdentifierNameSyntax)
        {
            receiver = getInnermostCaller(context.SemanticModel, invocation, context.CancellationToken);
        }
        if (receiver == null)
        {
            return;
        }

        if (_observeAccess == null)
        {
            analyzeOwnership(context, receiver, method, invocation);
        }

        string? relationship = getInvocationRelationship(method, out ETreeAccess access);
        if (relationship == null)
        {
            return;
        }

        analyzeAccess(context, receiver, relationship, access, invocation.Expression.GetLocation());
    }

    private void observeReflection(SyntaxNodeAnalysisContext context, IMethodSymbol method,
        InvocationExpressionSyntax invocation)
    {
        if (method.ContainingType.ToDisplayString() != "System.Type"
            || method.Name is not ("GetMethod" or "GetProperty" or "GetMember")
            || invocation.Expression is not MemberAccessExpressionSyntax { Expression: TypeOfExpressionSyntax typeOf }
            || invocation.ArgumentList.Arguments.Count == 0
            || context.SemanticModel.GetTypeInfo(typeOf.Type).Type is not INamedTypeSymbol receiver
            || !isEntityType(receiver))
        {
            return;
        }

        Optional<object?> name = context.SemanticModel.GetConstantValue(invocation.ArgumentList.Arguments[0].Expression);
        if (!name.HasValue || name.Value is not string memberName)
        {
            return;
        }

        for (INamedTypeSymbol? type = receiver; type != null; type = type.BaseType)
        {
            foreach (ISymbol member in type.GetMembers(memberName))
            {
                ETreeAccess access = ETreeAccess.Read;
                string? relationship = member switch
                {
                    IMethodSymbol candidate when method.Name != "GetProperty" =>
                        getInvocationRelationship(candidate, out access),
                    IPropertySymbol property when method.Name != "GetMethod" =>
                        getRelationship(property, invocation, context.SemanticModel, context.CancellationToken, out access, out _),
                    _ => null
                };
                if (relationship != null)
                {
                    _observeAccess?.Invoke(receiver, relationship, access.ToString(),
                        invocation.Expression.GetLocation(), "reflection");
                }
            }
        }
    }

    private void analyzeAssignment(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not AssignmentExpressionSyntax assignment)
        {
            return;
        }

        analyzeAssignmentTarget(context, assignment.Left,
            assignment.IsKind(SyntaxKind.SimpleAssignmentExpression));
    }

    private void analyzeAssignmentTarget(SyntaxNodeAnalysisContext context, ExpressionSyntax target,
        bool isSimpleAssignment)
    {
        if (target is ParenthesizedExpressionSyntax parenthesized)
        {
            analyzeAssignmentTarget(context, parenthesized.Expression, isSimpleAssignment);
            return;
        }

        if (target is TupleExpressionSyntax tuple)
        {
            foreach (ArgumentSyntax argument in tuple.Arguments)
            {
                analyzeAssignmentTarget(context, argument.Expression, true);
            }
            return;
        }

        IPropertySymbol? property = null;
        ITypeSymbol? receiver = null;
        Location location;

        if (target is MemberAccessExpressionSyntax memberAccess)
        {
            property = context.SemanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol as IPropertySymbol;
            receiver = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
            location = memberAccess.GetLocation();
        }
        else if (target is IdentifierNameSyntax identifier)
        {
            property = context.SemanticModel.GetSymbolInfo(identifier, context.CancellationToken).Symbol as IPropertySymbol;
            ObjectCreationExpressionSyntax? objectCreation = target.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>();
            receiver = objectCreation == null
                ? context.SemanticModel.GetEnclosingSymbol(identifier.SpanStart, context.CancellationToken)?.ContainingType as INamedTypeSymbol
                  ?? property?.ContainingType
                : context.SemanticModel.GetTypeInfo(objectCreation, context.CancellationToken).Type;
            location = identifier.GetLocation();
        }
        else if (target is ConditionalAccessExpressionSyntax conditionalAccess)
        {
            if (conditionalAccess.WhenNotNull is MemberBindingExpressionSyntax binding)
            {
                property = context.SemanticModel.GetSymbolInfo(binding, context.CancellationToken).Symbol as IPropertySymbol;
                receiver = getConditionalAccessReceiver(binding, context.SemanticModel, context.CancellationToken);
                location = binding.GetLocation();
            }
            else
            {
                return;
            }
        }
        else
        {
            return;
        }

        if (receiver == null || property == null)
        {
            return;
        }

        string? relationship = getPropertyRelationship(property, receiver);
        if (relationship == null)
        {
            return;
        }

        if (isSimpleAssignment)
        {
            analyzeAccess(context, receiver, relationship, ETreeAccess.Mutate, location);
            return;
        }

        analyzeAccess(context, receiver, relationship, ETreeAccess.Read, location);
        analyzeAccess(context, receiver, relationship, ETreeAccess.Mutate, location);
    }

    private static bool isIncrementOperand(SyntaxNode node)
    {
        SyntaxNode current = node;
        while (current.Parent is ParenthesizedExpressionSyntax)
        {
            current = current.Parent;
        }

        SyntaxNode? parent = current.Parent;
        if (parent is PrefixUnaryExpressionSyntax prefix)
        {
            return prefix.Operand == current
                && (prefix.IsKind(SyntaxKind.PreIncrementExpression)
                    || prefix.IsKind(SyntaxKind.PreDecrementExpression));
        }

        if (parent is PostfixUnaryExpressionSyntax postfix)
        {
            return postfix.Operand == current
                && (postfix.IsKind(SyntaxKind.PostIncrementExpression)
                    || postfix.IsKind(SyntaxKind.PostDecrementExpression));
        }

        return false;
    }

    private void analyzeIncrement(SyntaxNodeAnalysisContext context)
    {
        if (context.Node is not PrefixUnaryExpressionSyntax
            && context.Node is not PostfixUnaryExpressionSyntax)
        {
            return;
        }

        SyntaxNode operand = context.Node is PrefixUnaryExpressionSyntax prefix
            ? prefix.Operand
            : ((PostfixUnaryExpressionSyntax)context.Node).Operand;
        while (operand is ParenthesizedExpressionSyntax parenthesized)
        {
            operand = parenthesized.Expression;
        }
        IPropertySymbol? property = null;
        ITypeSymbol? receiver = null;
        Location location;
        if (operand is MemberAccessExpressionSyntax memberAccess)
        {
            property = context.SemanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol as IPropertySymbol;
            receiver = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
            location = memberAccess.GetLocation();
        }
        else if (operand is MemberBindingExpressionSyntax binding)
        {
            property = context.SemanticModel.GetSymbolInfo(binding, context.CancellationToken).Symbol as IPropertySymbol;
            receiver = getConditionalAccessReceiver(binding, context.SemanticModel, context.CancellationToken);
            location = binding.GetLocation();
        }
        else if (operand is IdentifierNameSyntax identifier)
        {
            property = context.SemanticModel.GetSymbolInfo(identifier, context.CancellationToken).Symbol as IPropertySymbol;
            receiver = context.SemanticModel.GetEnclosingSymbol(identifier.SpanStart, context.CancellationToken)?.ContainingType as INamedTypeSymbol;
            location = identifier.GetLocation();
        }
        else
        {
            return;
        }
        if (receiver == null || property == null)
        {
            return;
        }

        string? relationship = getPropertyRelationship(property, receiver);
        if (relationship == null)
        {
            return;
        }

        analyzeAccess(context, receiver, relationship, ETreeAccess.Read, location);
        analyzeAccess(context, receiver, relationship, ETreeAccess.Mutate, location);
    }

    private bool analyzeStaticSceneAnchor(SyntaxNodeAnalysisContext context, IMethodSymbol method,
        InvocationExpressionSyntax invocation)
    {
        string containingType = method.ContainingType.ToDisplayString();
        int argumentIndex = -1;
        string relationship = "";
        ETreeAccess access = ETreeAccess.Mutate;

        if (containingType == "Bliss.LevelSceneFactory" && method.Name == "Create")
        {
            argumentIndex = method.Parameters.Length > 1 ? 1 : -1;
            relationship = SCENE_ACCESS;
        }
        else if (containingType == "Bliss.LevelSceneFactory" && method.Name == "Enable")
        {
            argumentIndex = 0;
            relationship = SCENE_ACCESS;
        }
        else if (containingType == "Bliss.GameplaySubtreeMigration" && method.Name == "MigrateAsync")
        {
            argumentIndex = method.Parameters.Length > 1 ? 1 : -1;
            relationship = SCENE_ACCESS;
        }
        else if (containingType == "Bliss.GameplayWorldFactory" && method.Name == "Create")
        {
            argumentIndex = 0;
            relationship = CHILDREN_ACCESS;
        }
        else if (containingType == "Bliss.LogicSceneFactoryCore" && method.Name == "CreateLogicScene")
        {
            argumentIndex = 0;
            relationship = CHILDREN_ACCESS;
        }

        if (argumentIndex < 0 || argumentIndex >= method.Parameters.Length)
        {
            return false;
        }

        ArgumentSyntax? anchorArgument = null;
        string parameterName = method.Parameters[argumentIndex].Name;
        foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
        {
            if (argument.NameColon?.Name.Identifier.Text == parameterName)
            {
                anchorArgument = argument;
                break;
            }
        }

        if (anchorArgument == null && argumentIndex < invocation.ArgumentList.Arguments.Count)
        {
            anchorArgument = invocation.ArgumentList.Arguments[argumentIndex];
        }

        if (anchorArgument == null)
        {
            ITypeSymbol parameterType = method.Parameters[argumentIndex].Type;
            if (parameterType is INamedTypeSymbol namedParameter)
            {
                analyzeAccess(context, namedParameter, relationship, access, invocation.Expression.GetLocation());
            }
            return true;
        }

        ITypeSymbol? anchorType = context.SemanticModel.GetTypeInfo(
            anchorArgument.Expression, context.CancellationToken).Type;
        if (anchorType is not INamedTypeSymbol)
        {
            ITypeSymbol parameterType = method.Parameters[argumentIndex].Type;
            if (parameterType is INamedTypeSymbol namedParameter)
            {
                analyzeAccess(context, namedParameter, relationship, access, invocation.Expression.GetLocation());
            }
            return true;
        }

        analyzeAccess(context, (INamedTypeSymbol)anchorType, relationship, access, invocation.Expression.GetLocation());
        return true;
    }

    private static bool isInsideNameOf(SyntaxNode node)
    {
        for (SyntaxNode? current = node; current != null; current = current.Parent)
        {
            if (current is InvocationExpressionSyntax invocation
                && invocation.Expression is IdentifierNameSyntax identifier
                && identifier.Identifier.Text == "nameof")
            {
                return true;
            }
        }
        return false;
    }

    private static string? getRelationship(IPropertySymbol property, SyntaxNode node,
        SemanticModel semanticModel, System.Threading.CancellationToken cancellationToken,
        out ETreeAccess access, out ITypeSymbol receiver)
    {
        access = ETreeAccess.Read;
        receiver = property.ContainingType;

        if (node is MemberAccessExpressionSyntax memberAccess)
        {
            receiver = semanticModel.GetTypeInfo(memberAccess.Expression, cancellationToken).Type ?? property.ContainingType;
        }
        else if (node is MemberBindingExpressionSyntax binding)
        {
            receiver = getConditionalAccessReceiver(binding, semanticModel, cancellationToken) ?? property.ContainingType;
        }

        if (property.Name == "Children" || property.Name == "Components")
        {
            access = ETreeAccess.Mutate;
        }

        return getPropertyRelationship(property, receiver);
    }

    private static bool isEntityType(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol typeParameter)
        {
            return typeParameter.ConstraintTypes.Any(isEntityType);
        }

        INamedTypeSymbol? current = type as INamedTypeSymbol;
        while (current != null)
        {
            if (current.ToDisplayString() == "Bliss.Entity")
            {
                return true;
            }
            current = current.BaseType;
        }
        return type.ToDisplayString() == "Bliss.Entity";
    }

    private static void addEntityConstraints(ITypeSymbol type,
        System.Collections.Generic.List<INamedTypeSymbol> result)
    {
        if (type is INamedTypeSymbol namedType)
        {
            if ((isEntityType(namedType) || namedType.TypeKind == TypeKind.Interface)
                && !result.Any(existing => SymbolEqualityComparer.Default.Equals(existing, namedType)))
            {
                result.Add(namedType);
            }
            return;
        }

        if (type is ITypeParameterSymbol typeParameter)
        {
            foreach (ITypeSymbol constraint in typeParameter.ConstraintTypes)
            {
                addEntityConstraints(constraint, result);
            }
        }
    }

    private static string? getPropertyRelationship(IPropertySymbol property, ITypeSymbol receiver)
    {
        if (property.ContainingType.TypeKind != TypeKind.Interface
            && (!isEntityType(receiver)
                || !isBaseTypeOf(receiver, property.ContainingType)))
        {
            return null;
        }
        if (property.Name == "Parent")
        {
            return PARENT_ACCESS;
        }

        if (property.Name == "ChildCount"
            || property.Name == "GetChild"
            || property.Name == "ReadOnlyChildren"
            || property.Name == "Children")
        {
            return CHILDREN_ACCESS;
        }

        if (property.Name == "ComponentCount"
            || property.Name == "GetComponent"
            || property.Name == "ReadOnlyComponents"
            || property.Name == "Components")
        {
            return COMPONENT_ACCESS;
        }

        if (property.Name == "LogicScene"
            || property.Name == "Root"
            || property.Name == "SceneType"
            || property.Name == "GameplayWorld"
            || property.Name == "CurrentScene")
        {
            return SCENE_ACCESS;
        }

        return null;
    }

    private static bool isBaseTypeOf(ITypeSymbol receiver, ITypeSymbol candidate)
    {
        if (receiver is ITypeParameterSymbol typeParameter)
        {
            return typeParameter.ConstraintTypes.Any(constraint => isBaseTypeOf(constraint, candidate));
        }

        for (INamedTypeSymbol? current = receiver as INamedTypeSymbol;
            current != null;
            current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool isSceneEntityHelper(IMethodSymbol method)
    {
        return method.IsStatic
            && method.ContainingType.ToDisplayString() == "Bliss.EntityHelper"
            && method.Parameters.Length > 0
            && isEntityType(method.Parameters[0].Type)
            && (method.Name == "Scene" || method.Name == "RootScene" || method.Name == "Root");
    }

    private static bool isLevelGameWorldComponentHelper(IMethodSymbol method)
    {
        return method.IsStatic
            && method.ContainingType.ToDisplayString() == "Bliss.LevelGameWorldComponentHelper"
            && method.Name == "GetLevelGameplayWorld"
            && method.Parameters.Length > 0;
    }

    private static ITypeSymbol? getSceneEntityHelperAnchor(SyntaxNodeAnalysisContext context,
        IMethodSymbol method, IMethodSymbol helperMethod, InvocationExpressionSyntax invocation)
    {
        if (method.ReducedFrom != null)
        {
            if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
            {
                return context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
            }

            if (invocation.Expression is MemberBindingExpressionSyntax binding)
            {
                return getConditionalAccessReceiver(binding, context.SemanticModel, context.CancellationToken);
            }

            return null;
        }

        IParameterSymbol anchorParameter = helperMethod.Parameters[0];
        ArgumentSyntax? anchorArgument = invocation.ArgumentList.Arguments.FirstOrDefault(argument =>
            argument.NameColon?.Name.Identifier.Text == anchorParameter.Name);
        if (anchorArgument == null && invocation.ArgumentList.Arguments.Count > anchorParameter.Ordinal)
        {
            anchorArgument = invocation.ArgumentList.Arguments[anchorParameter.Ordinal];
        }

        return anchorArgument == null
            ? anchorParameter.Type
            : context.SemanticModel.GetTypeInfo(anchorArgument.Expression, context.CancellationToken).Type;
    }

    private static string? getInvocationRelationship(IMethodSymbol method, out ETreeAccess access)
    {
        access = ETreeAccess.Mutate;
        if (method.ReducedFrom != null
            && method.ContainingType.ToDisplayString() == "Bliss.LevelGameWorldComponentHelper"
            && method.Name == "GetLevelGameplayWorld")
        {
            access = ETreeAccess.Read;
            return SCENE_ACCESS;
        }
        if (method.ContainingType.ToDisplayString() == "Bliss.LevelGameWorldComponentHelper"
            && method.Name == "GetLevelGameplayWorld")
        {
            access = ETreeAccess.Read;
            return SCENE_ACCESS;
        }
        if (method.ContainingType.ToDisplayString() != "Bliss.Entity"
            && method.ContainingType.TypeKind != TypeKind.Interface)
        {
            return null;
        }
        if (method.Name == "SetParent")
        {
            return PARENT_ACCESS;
        }

        if (method.Name == "GetChild"
            || method.Name == "GetComponent"
            || method.Name == "Scene"
            || method.Name == "RootScene"
            || method.Name == "Root"
            || method.Name == "GetLevelGameplayWorld")
        {
            access = ETreeAccess.Read;
            if (method.Name == "GetComponent")
            {
                return COMPONENT_ACCESS;
            }
            if (method.Name == "GetChild")
            {
                return CHILDREN_ACCESS;
            }
            return SCENE_ACCESS;
        }

        if (method.Name.StartsWith("AddChild", StringComparison.Ordinal)
            || method.Name == "RemoveChild"
            || method.Name == "AddToChildren"
            || method.Name == "RemoveFromChildren")
        {
            return CHILDREN_ACCESS;
        }

        if (method.Name.StartsWith("AddComponent", StringComparison.Ordinal)
            || method.Name == "RemoveComponent"
            || method.Name == "GetComponent")
        {
            return COMPONENT_ACCESS;
        }

        return null;
    }

    private static void analyzeOwnership(SyntaxNodeAnalysisContext context, ITypeSymbol receiver,
        IMethodSymbol method, InvocationExpressionSyntax invocation)
    {
        INamedTypeSymbol? parentType = receiver as INamedTypeSymbol;
        INamedTypeSymbol? childType = null;
        bool isComponent = false;

        if (method.Name == "SetParent")
        {
            childType = receiver as INamedTypeSymbol;
            parentType = invocation.ArgumentList.Arguments.Count > 0
                ? context.SemanticModel.GetTypeInfo(invocation.ArgumentList.Arguments[0].Expression, context.CancellationToken).Type as INamedTypeSymbol
                : null;
            if (childType?.Name == "Entity" || childType?.TypeKind == TypeKind.Interface)
            {
                return;
            }
        }
        else if (method.Name.StartsWith("AddChild", StringComparison.Ordinal))
        {
            childType = getAddedType(context, method, invocation);
        }
        else if (method.Name.StartsWith("AddComponent", StringComparison.Ordinal))
        {
            isComponent = true;
            childType = getAddedType(context, method, invocation);
        }
        else
        {
            return;
        }

        if (parentType == null || childType == null)
        {
            return;
        }

        if (parentType.IsAbstract || childType.IsAbstract)
        {
            return;
        }

        string attributeName = isComponent
            ? "Bliss.Core.ComponentOfAttribute"
            : "Bliss.Core.ChildOfAttribute";
        System.Collections.Generic.List<AttributeData> constraints = getOwnershipAttributes(childType, attributeName);
        if (constraints.Count == 0)
        {
            return;
        }

        foreach (AttributeData attribute in constraints)
        {
            if (isParentAllowed(attribute, parentType))
            {
                return;
            }
        }

        string relationName = isComponent ? "ComponentOf" : "ChildOf";
        Diagnostic diagnostic = Diagnostic.Create(
            OwnershipConstraintAnalyzerRule.Rule,
            invocation.Expression.GetLocation(),
            $"Type '{childType.ToDisplayString()}' cannot be attached under '{parentType.ToDisplayString()}' for {relationName}.");
        context.ReportDiagnostic(diagnostic);
    }

    private static INamedTypeSymbol? getAddedType(SyntaxNodeAnalysisContext context, IMethodSymbol method,
        InvocationExpressionSyntax invocation)
    {
        if (method.TypeArguments.Length >= 1)
        {
            INamedTypeSymbol? typeArgument = method.TypeArguments[0] as INamedTypeSymbol;
            if (typeArgument?.ToDisplayString() == "Bliss.Entity"
                || typeArgument?.TypeKind == TypeKind.Interface)
            {
                return null;
            }
            if (typeArgument?.IsAbstract == true)
            {
                return null;
            }
            return typeArgument;
        }

        if (method.Name == "AddChild" && invocation.ArgumentList.Arguments.Count > 0)
        {
            ITypeSymbol argumentType = context.SemanticModel.GetTypeInfo(
                invocation.ArgumentList.Arguments[0].Expression, context.CancellationToken).Type;
            if (argumentType is INamedTypeSymbol
                && argumentType.SpecialType != SpecialType.System_Int32
                && argumentType.ToDisplayString() != "System.Type"
                && argumentType.ToDisplayString() != "Bliss.Entity"
                && argumentType.TypeKind != TypeKind.Interface)
            {
                INamedTypeSymbol namedArgumentType = (INamedTypeSymbol)argumentType;
                if (namedArgumentType.IsAbstract)
                {
                    return null;
                }
                return namedArgumentType;
            }
        }

        if (method.Name.StartsWith("AddComponent", StringComparison.Ordinal)
            && invocation.ArgumentList.Arguments.Count > 0)
        {
            ITypeSymbol argumentType = context.SemanticModel.GetTypeInfo(
                invocation.ArgumentList.Arguments[0].Expression, context.CancellationToken).Type;
            if (argumentType is INamedTypeSymbol
                && argumentType.ToDisplayString() != "System.Type"
                && argumentType.ToDisplayString() != "Bliss.Entity"
                && argumentType.TypeKind != TypeKind.Interface
                && ((INamedTypeSymbol)argumentType).IsAbstract == false)
            {
                return argumentType as INamedTypeSymbol;
            }
        }

        return null;
    }

    private static System.Collections.Generic.List<AttributeData> getOwnershipAttributes(
        INamedTypeSymbol childType, string attributeName)
    {
        var result = new System.Collections.Generic.List<AttributeData>();
        INamedTypeSymbol? current = childType;
        while (current != null)
        {
            foreach (AttributeData attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() == attributeName)
                {
                    result.Add(attribute);
                }
            }
            current = current.BaseType;
        }
        return result;
    }

    private static bool isParentAllowed(AttributeData attribute, INamedTypeSymbol parentType)
    {
        foreach (TypedConstant argument in attribute.ConstructorArguments)
        {
            if (argument.Kind == TypedConstantKind.Array)
            {
                foreach (TypedConstant value in argument.Values)
                {
                    if (value.Value is INamedTypeSymbol allowedType
                        && isAssignableOrEqual(parentType, allowedType))
                    {
                        return true;
                    }
                }
            }
            else if (argument.Value is INamedTypeSymbol allowedType
                && isAssignableOrEqual(parentType, allowedType))
            {
                return true;
            }
        }
        return false;
    }

    private static bool isAssignableOrEqual(INamedTypeSymbol parentType, INamedTypeSymbol allowedType)
    {
        if (allowedType.TypeKind == TypeKind.Interface)
        {
            if (SymbolEqualityComparer.Default.Equals(parentType, allowedType))
            {
                return true;
            }
            foreach (INamedTypeSymbol? parentInterface in parentType.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(parentInterface, allowedType))
                {
                    return true;
                }
            }
            return false;
        }

        INamedTypeSymbol? current = parentType;
        while (current != null)
        {
            if (SymbolEqualityComparer.Default.Equals(current, allowedType))
            {
                return true;
            }
            current = current.BaseType;
        }
        return false;
    }

    private void analyzeAccess(SyntaxNodeAnalysisContext context, ITypeSymbol receiver,
        string relationship, ETreeAccess requiredAccess, Location location)
    {
        if (_observeAccess != null)
        {
            string? reason = receiver is not INamedTypeSymbol or { TypeKind: TypeKind.Interface }
                or { IsAbstract: true } || receiver.ToDisplayString() == "Bliss.Entity" ? "non_concrete_target" : null;
            if (context.Node is InvocationExpressionSyntax invocation
                && context.SemanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol method
                && method.Parameters.Any(parameter => parameter.Type.ToDisplayString() == "System.Type"))
            {
                reason = "runtime_type";
            }
            if (reason != null)
            {
                _observeAccess(receiver, relationship, requiredAccess.ToString(), location, reason);
                return;
            }
        }

        var namedReceivers = new System.Collections.Generic.List<INamedTypeSymbol>();
        if (receiver is INamedTypeSymbol namedReceiver)
        {
            namedReceivers.Add(namedReceiver);
        }
        else
        {
            addEntityConstraints(receiver, namedReceivers);
        }

        if (namedReceivers.Count == 0)
        {
            return;
        }

        INamedTypeSymbol? caller = getInnermostCaller(context.SemanticModel, context.Node, context.CancellationToken);
        if (caller == null)
        {
            return;
        }

        INamedTypeSymbol? constrainedReceiver = null;
        foreach (INamedTypeSymbol candidate in namedReceivers)
        {
            System.Collections.Generic.List<AttributeData> attributes = getAccessAttributes(candidate, relationship);
            if (attributes.Count == 0)
            {
                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(caller, candidate)
                || isDeclarationTypeSelf(candidate, caller, relationship))
            {
                _observeAccess?.Invoke(receiver, relationship, requiredAccess.ToString(), location, "covered");
                return;
            }

            foreach (AttributeData attribute in attributes)
            {
                if (attribute.ConstructorArguments.Length > 0
                    && attribute.ConstructorArguments[0].Value is int accessValue
                    && (accessValue & (int)requiredAccess) == (int)requiredAccess
                    && isCallerApproved(attribute, caller))
                {
                    _observeAccess?.Invoke(receiver, relationship, requiredAccess.ToString(), location, "covered");
                    return;
                }
            }

            constrainedReceiver ??= candidate;
        }

        if (constrainedReceiver == null)
        {
            _observeAccess?.Invoke(receiver, relationship, requiredAccess.ToString(), location, "open");
            return;
        }

        if (_observeAccess != null)
        {
            _observeAccess(receiver, relationship, requiredAccess.ToString(), location, "denied");
            return;
        }

        string relationshipName = relationship switch
        {
            PARENT_ACCESS => "Parent",
            CHILDREN_ACCESS => "Children",
            COMPONENT_ACCESS => "Components",
            SCENE_ACCESS => "SceneContext",
            _ => "Tree"
        };
        string accessName = requiredAccess == ETreeAccess.Read ? "Read" : "Mutate";
        Diagnostic diagnostic = Diagnostic.Create(
            TreeAccessConstraintAnalyzerRule.Rule,
            location,
            $"Caller '{caller.ToDisplayString()}' cannot access {relationshipName}.{accessName} on '{constrainedReceiver.ToDisplayString()}'.");
        context.ReportDiagnostic(diagnostic);
    }

    private static INamedTypeSymbol? getInnermostCaller(SemanticModel semanticModel, SyntaxNode node,
        System.Threading.CancellationToken cancellationToken)
    {
        ISymbol? symbol = semanticModel.GetEnclosingSymbol(node.SpanStart, cancellationToken);
        while (symbol != null)
        {
            if (symbol is IMethodSymbol method)
            {
                return method.ContainingType;
            }
            if (symbol is IPropertySymbol property)
            {
                return property.ContainingType;
            }
            if (symbol is IFieldSymbol field)
            {
                return field.ContainingType;
            }
            symbol = symbol.ContainingSymbol;
        }
        return null;
    }

    private static System.Collections.Generic.List<AttributeData> getAccessAttributes(
        INamedTypeSymbol receiver, string relationship)
    {
        var result = new System.Collections.Generic.List<AttributeData>();
        if (receiver.TypeKind == TypeKind.Interface)
        {
            addAttributes(receiver, relationship, result);
            foreach (INamedTypeSymbol? baseInterface in receiver.AllInterfaces)
            {
                addAttributes(baseInterface, relationship, result);
            }
            return result;
        }

        INamedTypeSymbol? current = receiver;
        while (current != null)
        {
            addAttributes(current, relationship, result);
            current = current.BaseType;
        }
        return result;
    }

    private static void addAttributes(INamedTypeSymbol type, string relationship,
        System.Collections.Generic.List<AttributeData> result)
    {
        foreach (AttributeData attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == relationship)
            {
                result.Add(attribute);
            }
        }
    }

    private static bool isDeclarationTypeSelf(INamedTypeSymbol namedReceiver, INamedTypeSymbol caller, string relationship)
    {
        INamedTypeSymbol? current = namedReceiver;
        while (current != null)
        {
            foreach (AttributeData attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() == relationship)
                {
                    if (SymbolEqualityComparer.Default.Equals(caller, current))
                    {
                        return true;
                    }
                }
            }
            current = current.BaseType;
        }

        if (namedReceiver.TypeKind == TypeKind.Interface)
        {
            foreach (INamedTypeSymbol interfaceType in namedReceiver.AllInterfaces)
            {
                foreach (AttributeData attribute in interfaceType.GetAttributes())
                {
                    if (attribute.AttributeClass?.ToDisplayString() == relationship
                        && SymbolEqualityComparer.Default.Equals(caller, interfaceType))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static bool isCallerApproved(AttributeData attribute, INamedTypeSymbol caller)
    {
        if (attribute.ConstructorArguments.Length < 2)
        {
            return false;
        }

        TypedConstant callers = attribute.ConstructorArguments[1];
        if (callers.Kind != TypedConstantKind.Array)
        {
            return false;
        }

        foreach (TypedConstant callerConstant in callers.Values)
        {
            if (callerConstant.Value is not INamedTypeSymbol allowedType)
            {
                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(caller, allowedType))
            {
                return true;
            }

            if (allowedType.OriginalDefinition.ToDisplayString().StartsWith(SUBCLASS_OF, StringComparison.Ordinal)
                && allowedType.TypeArguments.Length == 1
                && allowedType.TypeArguments[0] is INamedTypeSymbol baseType)
            {
                if (caller.BaseType != null)
                {
                    INamedTypeSymbol? current = caller;
                    while (current != null)
                    {
                        if (SymbolEqualityComparer.Default.Equals(current, baseType))
                        {
                            break;
                        }

                        if (current.BaseType != null
                            && SymbolEqualityComparer.Default.Equals(current.BaseType, baseType))
                        {
                            return true;
                        }
                        current = current.BaseType;
                    }
                }
            }
        }

        return false;
    }
}
