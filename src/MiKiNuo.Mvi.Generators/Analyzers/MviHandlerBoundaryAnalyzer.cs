using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using MiKiNuo.Mvi.Generators.Diagnostics;

namespace MiKiNuo.Mvi.Generators.Analyzers;

/// <summary>
/// 阻止 Handler 中可静态确定的 async void、任务丢弃以及上下文或业务任务留存。
/// <para>
/// 允许局部等待、显式传递上下文和必要的同步资源；是否暗中启动未等待的操作仍由评审核对。
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MviHandlerBoundaryAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor AsyncVoidRule = new(
        DiagnosticIdCatalog.MviHandlerAsyncVoid, "Handler 不能声明 async void",
        "Handler“{0}”的方法“{1}”声明为 async void，框架无法等待；请改为返回 Task 或 ValueTask 的方法并由调用方等待。",
        "MviHandler", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor DiscardedTaskRule = new(
        DiagnosticIdCatalog.MviHandlerTaskDiscarded, "Handler 不能丢弃业务任务",
        "Handler“{0}”在“{1}”中丢弃了“{2}”返回的任务；请 await 或返回该任务，让框架等待业务完成。",
        "MviHandler", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor RetainedRule = new(
        DiagnosticIdCatalog.MviHandlerStateRetained, "Handler 不能保存上下文或业务任务",
        "Handler“{0}”把{1}保存到字段或属性“{2}”；上下文和业务任务只能用于本次调用，请改为局部变量或显式参数。",
        "MviHandler", DiagnosticSeverity.Error, true);

    /// <summary>获取支持的规则。</summary>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(AsyncVoidRule, DiscardedTaskRule, RetainedRule);

    /// <summary>注册方法声明与赋值检查。</summary>
    /// <param name="context">分析上下文。</param>
    public override void Initialize(AnalysisContext context)
    {
        if (context is null) throw new System.ArgumentNullException(nameof(context));
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        context.RegisterOperationAction(AnalyzeAnonymousFunction, OperationKind.AnonymousFunction);
        context.RegisterOperationAction(AnalyzeLocalFunction, OperationKind.LocalFunction);
        context.RegisterOperationAction(AnalyzeExpressionStatement, OperationKind.ExpressionStatement);
        context.RegisterOperationAction(AnalyzeAssignment, OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment);
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        IMethodSymbol method = (IMethodSymbol)context.Symbol;
        if (!method.IsAsync || !method.ReturnsVoid) return;
        // lambda 和本地函数由操作检查覆盖，避免同一处重复报告。
        if (method.MethodKind is MethodKind.AnonymousFunction or MethodKind.LocalFunction) return;
        // 标记方法的签名由生成器诊断，分析器只覆盖未标记的辅助方法。
        if (method.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == MviBoundarySymbols.HandleAttribute)) return;
        INamedTypeSymbol? owner = method.ContainingType;
        if (owner is null || MviBoundarySymbols.FindHandler(owner) is null) return;
        context.ReportDiagnostic(Diagnostic.Create(AsyncVoidRule, method.Locations.FirstOrDefault(), owner.Name, method.Name));
    }

    private static void AnalyzeAnonymousFunction(OperationAnalysisContext context)
    {
        IAnonymousFunctionOperation function = (IAnonymousFunctionOperation)context.Operation;
        if (!function.Symbol.IsAsync || !function.Symbol.ReturnsVoid) return;
        INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
        if (owner is null || MviBoundarySymbols.FindHandler(owner) is null) return;
        context.ReportDiagnostic(Diagnostic.Create(AsyncVoidRule, function.Syntax.GetLocation(), owner.Name, "lambda"));
    }

    private static void AnalyzeLocalFunction(OperationAnalysisContext context)
    {
        ILocalFunctionOperation function = (ILocalFunctionOperation)context.Operation;
        if (!function.Symbol.IsAsync || !function.Symbol.ReturnsVoid) return;
        INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
        if (owner is null || MviBoundarySymbols.FindHandler(owner) is null) return;
        context.ReportDiagnostic(Diagnostic.Create(AsyncVoidRule, function.Syntax.GetLocation(), owner.Name, function.Symbol.Name));
    }

    private static void AnalyzeExpressionStatement(OperationAnalysisContext context)
    {
        IExpressionStatementOperation statement = (IExpressionStatementOperation)context.Operation;
        IOperation expression = Unwrap(statement.Operation);
        // 赋值语句由赋值检查统一判定：保存到字段不是丢弃，显式丢弃也不会重复报告。
        if (expression is ISimpleAssignmentOperation or ICompoundAssignmentOperation or ICoalesceAssignmentOperation or IDeconstructionAssignmentOperation) return;
        if (!MviBoundarySymbols.IsTaskLike(expression.Type)) return;
        INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
        if (owner is null || MviBoundarySymbols.FindHandler(owner) is null) return;
        context.ReportDiagnostic(Diagnostic.Create(DiscardedTaskRule, statement.Syntax.GetLocation(), owner.Name, context.ContainingSymbol.Name, Describe(expression)));
    }

    private static void AnalyzeAssignment(OperationAnalysisContext context)
    {
        IOperation targetOperation;
        IOperation value;
        if (context.Operation is ISimpleAssignmentOperation simple) { targetOperation = simple.Target; value = simple.Value; }
        else if (context.Operation is ICoalesceAssignmentOperation coalesce) { targetOperation = coalesce.Target; value = coalesce.Value; }
        else return;
        ITypeSymbol? valueType = Unwrap(value).Type;
        bool task = MviBoundarySymbols.IsTaskLike(valueType);
        bool intentContext = MviBoundarySymbols.IsIntentContext(valueType);
        if (!task && !intentContext) return;
        INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
        if (owner is null || MviBoundarySymbols.FindHandler(owner) is null) return;
        if (targetOperation is IDiscardOperation)
        {
            if (task) context.ReportDiagnostic(Diagnostic.Create(DiscardedTaskRule, context.Operation.Syntax.GetLocation(), owner.Name, context.ContainingSymbol.Name, Describe(Unwrap(value))));
            return;
        }
        string? target = targetOperation switch
        {
            IFieldReferenceOperation field => field.Field.Name,
            IPropertyReferenceOperation property => property.Property.IsIndexer ? "this[]" : property.Property.Name,
            IArrayElementReferenceOperation => "数组元素",
            _ => null,
        };
        if (target is null) return;
        context.ReportDiagnostic(Diagnostic.Create(RetainedRule, targetOperation.Syntax.GetLocation(), owner.Name, intentContext ? "上下文" : "业务任务", target));
    }

    private static string Describe(IOperation expression)
        => expression is IInvocationOperation invocation
            ? invocation.TargetMethod.ContainingType.Name + "." + invocation.TargetMethod.Name
            : expression.Type?.Name ?? "任务";

    private static IOperation Unwrap(IOperation operation)
    {
        while (operation is IConversionOperation conversion) operation = conversion.Operand;
        return operation;
    }
}
