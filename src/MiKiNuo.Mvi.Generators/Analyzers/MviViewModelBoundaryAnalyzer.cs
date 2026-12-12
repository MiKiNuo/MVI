using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using MiKiNuo.Mvi.Generators.Diagnostics;

namespace MiKiNuo.Mvi.Generators.Analyzers;

/// <summary>
/// 阻止 ViewModel 中可静态确定的业务调用和草稿或业务状态修改。
/// <para>
/// 允许只读展示计算和私有纯辅助方法；构造函数与释放钩子可以初始化或清理草稿缓冲，但不能执行业务操作。
/// 不能仅凭存在普通方法或类型名判断越界。
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MviViewModelBoundaryAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor BusinessCallRule = new(
        DiagnosticIdCatalog.MviViewModelBusinessCall, "ViewModel 不能直接执行业务",
        "ViewModel“{0}”在“{1}”中直接调用“{2}”；业务操作应移至 Handler，由命令或绑定发起。",
        "MviViewModel", DiagnosticSeverity.Error, true, customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor StateMutationRule = new(
        DiagnosticIdCatalog.MviViewModelStateMutation, "ViewModel 不能修改草稿或业务状态",
        "ViewModel“{0}”在“{1}”中修改“{2}”；展示计算只能读取，请通过命令或绑定提交。",
        "MviViewModel", DiagnosticSeverity.Error, true);

    /// <summary>获取支持的规则。</summary>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(BusinessCallRule, StateMutationRule);

    /// <summary>注册调用与赋值检查。</summary>
    /// <param name="context">分析上下文。</param>
    public override void Initialize(AnalysisContext context)
    {
        if (context is null) throw new System.ArgumentNullException(nameof(context));
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // 服务标记分散在各个类型上：先收集，再在编译结束时统一判定，避免依赖动作执行顺序。
            var services = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            var pending = new ConcurrentBag<Candidate>();
            start.RegisterSymbolAction(symbolContext => CollectService(symbolContext, services), SymbolKind.NamedType);
            start.RegisterOperationAction(operationContext => AnalyzeInvocation(operationContext, pending), OperationKind.Invocation);
            start.RegisterOperationAction(AnalyzeAssignment, OperationKind.SimpleAssignment, OperationKind.CompoundAssignment, OperationKind.Increment, OperationKind.Decrement);
            start.RegisterCompilationEndAction(endContext =>
            {
                foreach (Candidate candidate in pending)
                    if (IsService(candidate.Receiver, services))
                        endContext.ReportDiagnostic(Diagnostic.Create(BusinessCallRule, candidate.Location, candidate.ViewModel, candidate.Member, candidate.Called));
            });
        });
    }

    private static void CollectService(SymbolAnalysisContext context, ConcurrentDictionary<INamedTypeSymbol, byte> services)
    {
        INamedTypeSymbol type = (INamedTypeSymbol)context.Symbol;
        foreach (AttributeData attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != MviBoundarySymbols.DiServiceAttribute) continue;
            services.TryAdd(type.OriginalDefinition, 0);
            foreach (var argument in attribute.NamedArguments)
                if (argument.Key == "ServiceType" && argument.Value.Value is INamedTypeSymbol service) services.TryAdd(service.OriginalDefinition, 0);
        }
    }

    private static bool IsService(INamedTypeSymbol type, ConcurrentDictionary<INamedTypeSymbol, byte> services)
    {
        // 直接标记覆盖本编译单元和引用程序集；ServiceType 接口登记覆盖在源声明中注册的服务。
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
            if (services.ContainsKey(current.OriginalDefinition)
                || current.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == MviBoundarySymbols.DiServiceAttribute))
                return true;
        return false;
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, ConcurrentBag<Candidate> pending)
    {
        IInvocationOperation operation = (IInvocationOperation)context.Operation;
        INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
        if (owner is null || MviBoundarySymbols.FindViewModel(owner) is null) return;
        IMethodSymbol method = operation.TargetMethod;
        string member = method.ContainingType.Name + "." + method.Name;
        if (MviBoundarySymbols.IsSetProperty(method))
        {
            // 构造函数和释放钩子可以初始化或清理草稿缓冲，但不能借机执行业务操作。
            if (context.ContainingSymbol is IMethodSymbol containing && MviBoundarySymbols.IsLifecycle(containing)) return;
            context.ReportDiagnostic(Diagnostic.Create(StateMutationRule, operation.Syntax.GetLocation(), owner.Name, context.ContainingSymbol.Name, member));
            return;
        }
        if (operation.Instance is not null && MviBoundarySymbols.IsStateRooted(operation.Instance)
            && MviBoundarySymbols.IsMutableCollection(operation.Instance.Type ?? method.ContainingType)
            && MviBoundarySymbols.IsMutator(method.Name))
        {
            context.ReportDiagnostic(Diagnostic.Create(StateMutationRule, operation.Syntax.GetLocation(), owner.Name, context.ContainingSymbol.Name, "State"));
            return;
        }
        INamedTypeSymbol? receiver = (operation.Instance?.Type ?? method.ContainingType) as INamedTypeSymbol;
        if (receiver is null) return;
        if (MviBoundarySymbols.IsDispatch(method) || MviBoundarySymbols.IsMediator(receiver) || MviBoundarySymbols.IsHandler(receiver) || MviBoundarySymbols.IsIo(receiver))
        {
            context.ReportDiagnostic(Diagnostic.Create(BusinessCallRule, operation.Syntax.GetLocation(), owner.Name, context.ContainingSymbol.Name, member));
            return;
        }
        pending.Add(new Candidate(operation.Syntax.GetLocation(), owner.Name, context.ContainingSymbol.Name, member, receiver.OriginalDefinition));
    }

    private static void AnalyzeAssignment(OperationAnalysisContext context)
    {
        INamedTypeSymbol? owner = context.ContainingSymbol.ContainingType;
        if (owner is null || MviBoundarySymbols.FindViewModel(owner) is null) return;
        if (context.ContainingSymbol is not IMethodSymbol containing || MviBoundarySymbols.IsLifecycle(containing)) return;
        IOperation targetOperation = context.Operation switch
        {
            ISimpleAssignmentOperation simple => simple.Target,
            ICompoundAssignmentOperation compound => compound.Target,
            IIncrementOrDecrementOperation change => change.Target,
            _ => context.Operation,
        };
        ISymbol? target = Target(targetOperation);
        if (target is not null && IsDeclaredIn(target, owner))
        {
            context.ReportDiagnostic(Diagnostic.Create(StateMutationRule, context.Operation.Syntax.GetLocation(), owner.Name, containing.Name, target.Name));
            return;
        }
        // 业务状态图上的任何写入（属性、字段、数组元素或索引器）都属于修改业务状态。
        if (MviBoundarySymbols.IsStateRooted(targetOperation))
            context.ReportDiagnostic(Diagnostic.Create(StateMutationRule, context.Operation.Syntax.GetLocation(), owner.Name, containing.Name, "State"));
    }

    private static ISymbol? Target(IOperation operation)
    {
        while (operation is IConversionOperation conversion) operation = conversion.Operand;
        return operation switch
        {
            IFieldReferenceOperation field => field.Field,
            IPropertyReferenceOperation property => property.Property,
            _ => null,
        };
    }

    private static bool IsDeclaredIn(ISymbol member, INamedTypeSymbol owner)
    {
        for (INamedTypeSymbol? current = owner; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(member.ContainingType, current)) return true;
        return false;
    }

    private sealed class Candidate(Location location, string viewModel, string member, string called, INamedTypeSymbol receiver)
    {
        internal Location Location { get; } = location;
        internal string ViewModel { get; } = viewModel;
        internal string Member { get; } = member;
        internal string Called { get; } = called;
        internal INamedTypeSymbol Receiver { get; } = receiver;
    }
}
