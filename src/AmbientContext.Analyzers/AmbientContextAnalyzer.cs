using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AmbientContext.Analyzers;

/// <summary>
/// Reports ambient context usage that can run outside, or capture a stale value from, an ambient scope.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AmbientContextAnalyzer : DiagnosticAnalyzer
{
    private const string GeneratorName = "AmbientContext.Generators";
    private const string ScopeMethodPrefix = "ExecuteAs";
    private const string ClearingMethodPrefix = "ExecuteWithout";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            AmbientContextAnalyzerDiagnosticDescriptors.TaskRun,
            AmbientContextAnalyzerDiagnosticDescriptors.ThreadPoolQueue,
            AmbientContextAnalyzerDiagnosticDescriptors.TaskFactoryStartNew,
            AmbientContextAnalyzerDiagnosticDescriptors.DeferredResult,
            AmbientContextAnalyzerDiagnosticDescriptors.OptionalReadInQueryFilter,
            AmbientContextAnalyzerDiagnosticDescriptors.CapturedByDbContext,
            AmbientContextAnalyzerDiagnosticDescriptors.ThreadStart);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeScope, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeAmbientRead, SyntaxKind.SimpleMemberAccessExpression);
    }

    private static void AnalyzeScope(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        // Every invocation in the compilation passes through here, so rule out the vast majority by name
        // before paying for a symbol lookup.
        if (GetInvokedName(invocation)?.StartsWith(ScopeMethodPrefix, StringComparison.Ordinal) != true ||
            context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol
                is not IMethodSymbol scopeMethod ||
            !IsGeneratedByAmbientContext(scopeMethod.ContainingType))
        {
            return;
        }

        var delegates = invocation.ArgumentList.Arguments
            .Select(static argument => argument.Expression)
            .OfType<AnonymousFunctionExpressionSyntax>()
            .ToArray();

        ReportDeferredResult(context, invocation, scopeMethod, delegates);

        foreach (var scopeDelegate in delegates)
        {
            ReportDetachedWork(context, scopeMethod, scopeDelegate);
        }
    }

    private static void ReportDetachedWork(
        SyntaxNodeAnalysisContext context,
        IMethodSymbol scopeMethod,
        AnonymousFunctionExpressionSyntax scopeDelegate)
    {
        foreach (var candidate in scopeDelegate.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (GetInvokedName(candidate) is not ("Run" or "StartNew" or "QueueUserWorkItem" or "Start") ||
                context.SemanticModel.GetSymbolInfo(candidate, context.CancellationToken).Symbol
                    is not IMethodSymbol scheduler)
            {
                continue;
            }

            var descriptor = (scheduler.Name, GetFullMetadataName(scheduler.ContainingType)) switch
            {
                ("Run", "System.Threading.Tasks.Task") => AmbientContextAnalyzerDiagnosticDescriptors.TaskRun,
                ("StartNew", "System.Threading.Tasks.TaskFactory") =>
                    AmbientContextAnalyzerDiagnosticDescriptors.TaskFactoryStartNew,
                ("QueueUserWorkItem", "System.Threading.ThreadPool") =>
                    AmbientContextAnalyzerDiagnosticDescriptors.ThreadPoolQueue,
                ("Start", "System.Threading.Thread") => AmbientContextAnalyzerDiagnosticDescriptors.ThreadStart,
                _ => null
            };

            if (descriptor is null)
            {
                continue;
            }

            // A task that is awaited or handed back still belongs to the scope and legitimately reads the
            // ambient value. Thread pool items and threads have no result to observe, so they are always
            // detached.
            var returnsTask = scheduler.ContainingType.Name is "Task" or "TaskFactory";

            if (returnsTask &&
                IsResultObserved(candidate, scopeDelegate, context.SemanticModel, context.CancellationToken))
            {
                continue;
            }

            if (IsFlowCutOff(candidate, scopeDelegate, scopeMethod, context.SemanticModel, context.CancellationToken))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(descriptor, candidate.GetLocation()));
        }
    }

    /// <summary>
    /// Determines whether the task produced by <paramref name="invocation"/> is consumed: awaited, returned,
    /// passed on, or stored somewhere it can be observed later.
    /// </summary>
    private static bool IsResultObserved(
        InvocationExpressionSyntax invocation,
        AnonymousFunctionExpressionSyntax scopeDelegate,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        // Step out through syntax that merely passes the task along, such as Task.Run(...).ConfigureAwait(false).
        ExpressionSyntax expression = invocation;

        while (true)
        {
            switch (expression.Parent)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized;
                    continue;
                case CastExpressionSyntax cast:
                    expression = cast;
                    continue;
                case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax chained } memberAccess
                    when memberAccess.Expression == expression:
                    expression = chained;
                    continue;
            }

            break;
        }

        switch (expression.Parent)
        {
            case ExpressionStatementSyntax:
                return false;

            case AssignmentExpressionSyntax assignment when assignment.Right == expression:
                return semanticModel.GetSymbolInfo(assignment.Left, cancellationToken).Symbol switch
                {
                    IDiscardSymbol => false,
                    ILocalSymbol local => IsReferenced(local, assignment.Left),
                    _ => true
                };

            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }:
                return semanticModel.GetDeclaredSymbol(declarator, cancellationToken) is not ILocalSymbol declared ||
                    IsReferenced(declared, declarator);

            // The expression body of a nested lambda: observed unless that lambda returns nothing.
            case AnonymousFunctionExpressionSyntax nested when nested.ExpressionBody == expression:
                return semanticModel.GetSymbolInfo(nested, cancellationToken).Symbol
                    is not IMethodSymbol { ReturnsVoid: true };

            default:
                return true;
        }

        // A local that nothing reads again is as discarded as "_ = Task.Run(...)".
        bool IsReferenced(ILocalSymbol local, SyntaxNode definition)
        {
            return scopeDelegate.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Any(identifier =>
                    identifier != definition &&
                    identifier.Identifier.ValueText == local.Name &&
                    SymbolEqualityComparer.Default.Equals(
                        semanticModel.GetSymbolInfo(identifier, cancellationToken).Symbol,
                        local));
        }
    }

    /// <summary>
    /// Determines whether work scheduled at <paramref name="node"/> is prevented from inheriting the scope's
    /// ambient value.
    /// </summary>
    private static bool IsFlowCutOff(
        SyntaxNode node,
        AnonymousFunctionExpressionSyntax scopeDelegate,
        IMethodSymbol scopeMethod,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        for (var current = node; current != scopeDelegate && current.Parent is { } parent; current = parent)
        {
            switch (parent)
            {
                // using (ExecutionContext.SuppressFlow()) { ... }
                case UsingStatementSyntax usingStatement
                    when IsSuppressFlow(usingStatement.Expression) ||
                        usingStatement.Declaration?.Variables.Any(variable =>
                            IsSuppressFlow(variable.Initializer?.Value)) == true:
                    return true;

                // using var _ = ExecutionContext.SuppressFlow(); earlier in an enclosing block.
                case BlockSyntax block
                    when block.Statements
                        .TakeWhile(statement => statement != current)
                        .OfType<LocalDeclarationStatementSyntax>()
                        .Any(declaration =>
                            !declaration.UsingKeyword.IsKind(SyntaxKind.None) &&
                            declaration.Declaration.Variables.Any(variable =>
                                IsSuppressFlow(variable.Initializer?.Value))):
                    return true;

                case InvocationExpressionSyntax wrapper
                    when semanticModel.GetSymbolInfo(wrapper, cancellationToken).Symbol is IMethodSymbol method &&
                        (IsSuppressFor(method) || IsClearingScopeFor(method, scopeMethod)):
                    return true;
            }
        }

        return false;

        bool IsSuppressFlow(ExpressionSyntax? expression)
        {
            return expression is InvocationExpressionSyntax invocation &&
                GetInvokedName(invocation) == "SuppressFlow" &&
                semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method &&
                GetFullMetadataName(method.ContainingType) == "System.Threading.ExecutionContext";
        }
    }

    private static bool IsSuppressFor(IMethodSymbol method)
    {
        return method.Name == "SuppressFor" &&
            GetFullMetadataName(method.ContainingType) == "AmbientContext.Core.AmbientContextFlow";
    }

    private static bool IsClearingScopeFor(IMethodSymbol method, IMethodSymbol scopeMethod)
    {
        // ExecuteWithoutX only clears X, so it only silences warnings raised for an ExecuteAsX scope of the
        // same generated context type.
        return method.Name.StartsWith(ClearingMethodPrefix, StringComparison.Ordinal) &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, scopeMethod.ContainingType);
    }

    private static void ReportDeferredResult(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax invocation,
        IMethodSymbol scopeMethod,
        IReadOnlyList<AnonymousFunctionExpressionSyntax> delegates)
    {
        if (scopeMethod.TypeArguments.Length != 1)
        {
            return;
        }

        var resultType = scopeMethod.TypeArguments[0];

        // IQueryable<T> and IAsyncEnumerable<T> are lazy by contract. IEnumerable<T> is also what a
        // materialized list looks like through an interface, so it is only reported when the delegate visibly
        // returns a lazy sequence.
        var isDeferred = IsLazyByContract(resultType) ||
            (IsEnumerableInterface(resultType) &&
                delegates
                    .SelectMany(GetReturnedExpressions)
                    .Any(returned => IsLazySequence(returned, context.SemanticModel, context.CancellationToken)));

        if (isDeferred)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                AmbientContextAnalyzerDiagnosticDescriptors.DeferredResult,
                invocation.GetLocation(),
                resultType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        }
    }

    private static bool IsLazyByContract(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol namedType &&
            GetFullMetadataName(namedType.OriginalDefinition) is
                "System.Collections.Generic.IAsyncEnumerable`1" or
                "System.Linq.IOrderedEnumerable`1" or
                "System.Linq.IQueryable" or
                "System.Linq.IQueryable`1" or
                "System.Linq.IOrderedQueryable" or
                "System.Linq.IOrderedQueryable`1")
        {
            return true;
        }

        // Concrete queryables such as DbSet<T> are deferred too; materialized collections never implement IQueryable.
        return type.AllInterfaces.Any(static item => GetFullMetadataName(item) == "System.Linq.IQueryable");
    }

    private static bool IsEnumerableInterface(ITypeSymbol type)
    {
        return type.SpecialType is SpecialType.System_Collections_IEnumerable ||
            type.OriginalDefinition.SpecialType is SpecialType.System_Collections_Generic_IEnumerable_T;
    }

    private static IEnumerable<ExpressionSyntax> GetReturnedExpressions(AnonymousFunctionExpressionSyntax function)
    {
        if (function.ExpressionBody is { } expressionBody)
        {
            return new[] { expressionBody };
        }

        // Return statements of nested lambdas and local functions belong to those functions, not this one.
        return function.Body
            .DescendantNodes(static node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<ReturnStatementSyntax>()
            .Select(static statement => statement.Expression)
            .OfType<ExpressionSyntax>();
    }

    private static bool IsLazySequence(
        ExpressionSyntax expression,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        // Look through wrappers that do not change what the sequence is.
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    continue;
                case AwaitExpressionSyntax awaited:
                    expression = awaited.Expression;
                    continue;
                case InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 1 } arguments } fromResult
                    when GetInvokedName(fromResult) == "FromResult":
                    expression = arguments[0].Expression;
                    continue;
            }

            break;
        }

        if (expression is QueryExpressionSyntax)
        {
            return true;
        }

        if (semanticModel.GetTypeInfo(expression, cancellationToken).Type is { } type && IsLazyByContract(type))
        {
            return true;
        }

        if (expression is not InvocationExpressionSyntax invocation ||
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
        {
            return false;
        }

        // LINQ operators that return a sequence interface are lazy; ToList, ToArray, and the like return
        // concrete collections and are excluded by the return type. Empty and AsEnumerable are not lazy.
        if (GetFullMetadataName(method.ContainingType) == "System.Linq.Enumerable")
        {
            return method.Name is not ("Empty" or "AsEnumerable") && IsEnumerableInterface(method.ReturnType);
        }

        // An iterator method declared in this compilation.
        return method.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(cancellationToken)
                .DescendantNodes(static node => node is not AnonymousFunctionExpressionSyntax)
                .OfType<YieldStatementSyntax>()
                .Any());
    }

    private static void AnalyzeAmbientRead(SyntaxNodeAnalysisContext context)
    {
        var memberAccess = (MemberAccessExpressionSyntax)context.Node;
        var name = memberAccess.Name.Identifier.ValueText;

        if (name is not ("Current" or "CurrentOrDefault" or "HasCurrent" or "TryGetCurrent"))
        {
            return;
        }

        var symbol = context.SemanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol;

        if (symbol is null || !IsAmbientAccessorType(symbol.ContainingType))
        {
            return;
        }

        if (name != "Current" &&
            (IsInsideQueryFilter(memberAccess, context.SemanticModel, context.CancellationToken) ||
             IsInsideMemberUsedByQueryFilter(memberAccess, context.SemanticModel, context.CancellationToken)))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                AmbientContextAnalyzerDiagnosticDescriptors.OptionalReadInQueryFilter,
                memberAccess.GetLocation(),
                name));
            return;
        }

        if (IsCapturedByDbContext(memberAccess, context.SemanticModel, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                AmbientContextAnalyzerDiagnosticDescriptors.CapturedByDbContext,
                memberAccess.GetLocation(),
                name));
        }
    }

    private static bool IsAmbientAccessorType(INamedTypeSymbol? type)
    {
        return type is not null &&
            (IsGeneratedByAmbientContext(type) ||
             GetFullMetadataName(type.OriginalDefinition) == "AmbientContext.Core.AmbientContextRuntime`2");
    }

    private static bool IsInsideQueryFilter(
        SyntaxNode node,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        return node.Ancestors()
            .OfType<LambdaExpressionSyntax>()
            .Any(lambda => IsQueryFilter(lambda, semanticModel, cancellationToken));
    }

    private static bool IsQueryFilter(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        return lambda.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation } &&
            GetInvokedName(invocation) == "HasQueryFilter" &&
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method &&
            method.ContainingNamespace.ToDisplayString().StartsWith(
                "Microsoft.EntityFrameworkCore",
                StringComparison.Ordinal);
    }

    /// <summary>
    /// Determines whether <paramref name="node"/> sits in a property or method of a <c>DbContext</c> that a
    /// query filter of the same type declaration evaluates, which is the recommended way to read an ambient
    /// value per query.
    /// </summary>
    private static bool IsInsideMemberUsedByQueryFilter(
        SyntaxNode node,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var member = node.Ancestors().FirstOrDefault(static ancestor =>
            ancestor is PropertyDeclarationSyntax or MethodDeclarationSyntax);

        if (member?.Parent is not TypeDeclarationSyntax typeDeclaration ||
            semanticModel.GetDeclaredSymbol(member, cancellationToken) is not { } memberSymbol ||
            !IsDbContext(memberSymbol.ContainingType))
        {
            return false;
        }

        return typeDeclaration.DescendantNodes()
            .OfType<LambdaExpressionSyntax>()
            .Where(lambda => IsQueryFilter(lambda, semanticModel, cancellationToken))
            .SelectMany(static lambda => lambda.DescendantNodes().OfType<IdentifierNameSyntax>())
            .Any(identifier =>
                identifier.Identifier.ValueText == memberSymbol.Name &&
                SymbolEqualityComparer.Default.Equals(
                    semanticModel.GetSymbolInfo(identifier, cancellationToken).Symbol,
                    memberSymbol));
    }

    private static bool IsCapturedByDbContext(
        SyntaxNode node,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var ancestor in node.Ancestors())
        {
            switch (ancestor)
            {
                // Expression trees such as query filters are re-evaluated for every query.
                case LambdaExpressionSyntax lambda when IsExpressionTree(lambda, semanticModel, cancellationToken):
                    return false;
                case ConstructorDeclarationSyntax:
                case FieldDeclarationSyntax:
                case MethodDeclarationSyntax { Identifier.ValueText: "OnModelCreating" }:
                case PropertyDeclarationSyntax property when property.Initializer?.Span.Contains(node.Span) == true:
                    return IsDbContext(GetContainingType(ancestor, semanticModel, cancellationToken));
                case MemberDeclarationSyntax:
                    return false;
            }
        }

        return false;
    }

    private static bool IsExpressionTree(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        return semanticModel.GetTypeInfo(lambda, cancellationToken).ConvertedType is INamedTypeSymbol type &&
            GetFullMetadataName(type.OriginalDefinition) == "System.Linq.Expressions.Expression`1";
    }

    private static INamedTypeSymbol? GetContainingType(
        SyntaxNode member,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        return member.Parent is TypeDeclarationSyntax type
            ? semanticModel.GetDeclaredSymbol(type, cancellationToken)
            : null;
    }

    private static bool IsDbContext(INamedTypeSymbol? type)
    {
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
        {
            if (GetFullMetadataName(current) == "Microsoft.EntityFrameworkCore.DbContext")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the simple name of the method an invocation calls, without consulting the semantic model.
    /// </summary>
    private static string? GetInvokedName(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier.ValueText,
            SimpleNameSyntax simpleName => simpleName.Identifier.ValueText,
            _ => null
        };
    }

    private static string GetFullMetadataName(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return string.Empty;
        }

        return type.ContainingNamespace is { IsGlobalNamespace: false } containingNamespace
            ? $"{containingNamespace.ToDisplayString()}.{type.MetadataName}"
            : type.MetadataName;
    }

    private static bool IsGeneratedByAmbientContext(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        foreach (var attribute in type.GetAttributes())
        {
            if (GetFullMetadataName(attribute.AttributeClass) == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
                attribute.ConstructorArguments.Length > 0 &&
                attribute.ConstructorArguments[0].Value is string toolName &&
                string.Equals(toolName, GeneratorName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
