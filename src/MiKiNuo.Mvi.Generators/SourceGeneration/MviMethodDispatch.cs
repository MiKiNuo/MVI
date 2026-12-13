using MiKiNuo.Mvi.Generators.Diagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
namespace MiKiNuo.Mvi.Generators.SourceGeneration;
internal static class MviMethodDispatch
{
    private static readonly DiagnosticDescriptor Invalid = new(DiagnosticIdCatalog.MviPipelineDeclarationInvalid, "处理方法声明无效", "{0}", "MviPipeline", DiagnosticSeverity.Error, true);
    internal static void Register(IncrementalGeneratorInitializationContext context, bool intent)
    {
        var candidates = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax c && c.BaseList is not null,
            (ctx, token) => Analyze(ctx, token, intent)).Where(static result => result is not null);
        context.RegisterSourceOutput(candidates, static (output, result) =>
        {
            foreach (Diagnostic diagnostic in result!.Diagnostics) output.ReportDiagnostic(diagnostic);
            if (result.Source is not null) output.AddSource(result.Hint, SourceText.From(result.Source, Encoding.UTF8));
        });
    }
    private static Result? Analyze(GeneratorSyntaxContext context, CancellationToken token, bool intent)
    {
        if (context.SemanticModel.GetDeclaredSymbol(context.Node, token) is not INamedTypeSymbol type) return null;
        string baseName = intent ? "MiKiNuo.Mvi.Runtime.MVI.Intent.MviIntentHandler`2" : "MiKiNuo.Mvi.Runtime.MVI.Reducer.MviReducerBase`1";
        var compilation = (CSharpCompilation)context.SemanticModel.Compilation;
        INamedTypeSymbol? definition = compilation.GetTypeByMetadataName(baseName);
        INamedTypeSymbol? parent = type.BaseType;
        while (parent is not null && !SymbolEqualityComparer.Default.Equals(parent.OriginalDefinition, definition)) parent = parent.BaseType;
        if (parent is null) return null;
        SyntaxReference? owner = type.DeclaringSyntaxReferences.FirstOrDefault(reference => reference.GetSyntax(token) is ClassDeclarationSyntax c && c.BaseList is not null);
        if (owner is not null && (owner.SyntaxTree != context.Node.SyntaxTree || owner.Span != context.Node.Span)) return null;
        string entry = intent ? "HandleAsync" : "Reduce";
        var errors = new List<Diagnostic>();
        void Error(ISymbol at, string text) => errors.Add(Diagnostic.Create(Invalid, at.Locations.FirstOrDefault(), text));
        if (type.GetMembers(entry).OfType<IMethodSymbol>().Any(m => m.IsOverride))
        {
            if (!intent) return null;
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(method => method.GetAttributes().Any(IsDirectRoute)))
                Error(method, "覆写 HandleAsync 时不能同时声明 MviRouteHandler；请使用生成式分发。");
            return errors.Count == 0 ? null : new Result(type.ToDisplayString() + ".HandleAsync.g.cs", null, errors);
        }
        if (type.ContainingType is not null || type.Arity != 0 || type.IsAbstract || !type.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(token) is ClassDeclarationSyntax c && c.Modifiers.Any(SyntaxKind.PartialKeyword)))
            Error(type, "生成式 Handler/Reducer 必须为顶层非泛型、非抽象 partial class。");
        string S(ITypeSymbol t) => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        ITypeSymbol state = parent.TypeArguments[0];
        string stateName = S(state);
        ITypeSymbol input = intent ? parent.TypeArguments[1] : compilation.GetTypeByMetadataName("MiKiNuo.Mvi.Abstractions.MVI.Mutation.IMviMutation`1")!.Construct(state);
        INamedTypeSymbol? contextDefinition = compilation.GetTypeByMetadataName("MiKiNuo.Mvi.Runtime.MVI.Intent.IIntentContext`1");
        INamedTypeSymbol? tokenType = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        INamedTypeSymbol? taskType = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        INamedTypeSymbol? valueTaskType = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask");
        string attrName = intent ? "MiKiNuo.Mvi.Abstractions.MVI.Intent.MviHandleAttribute" : "MiKiNuo.Mvi.Abstractions.MVI.Reducer.MviReduceAttribute";
        string messageName = intent ? "Intent" : "Mutation";
        // 分发类型必须具体：抽象基类或接口参数会生成兜底分支，掩盖未注册的输入。
        bool IsMessage(INamedTypeSymbol named)
        {
            if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || named.IsAbstract) return false;
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T) return false;
            Conversion conversion = compilation.ClassifyConversion(named, input);
            return conversion.IsImplicit && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing);
        }
        var methods = new List<Entry>();
        var groups = new Dictionary<string, int>();
        var registered = new Dictionary<INamedTypeSymbol, IMethodSymbol>(SymbolEqualityComparer.Default);
        int marked = 0;
        foreach (IMethodSymbol method in type.GetMembers().OfType<IMethodSymbol>())
        {
            var attribute = method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == attrName || intent && IsDirectRoute(a));
            if (attribute is null) continue;
            int policy = attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Concurrency").Value.Value as int? ?? 0;
            string? group = attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Group").Value.Value as string;
            if (group is not null)
            {
                if (groups.TryGetValue(group, out int previous) && previous != policy)
                    Error(method, $"并发组“{group}”的 Concurrency 必须一致。");
                groups[group] = policy;
            }
            marked++;
            if (method.IsGenericMethod) { Error(method, "处理方法不能声明泛型参数。"); continue; }
            if (method.IsAbstract) { Error(method, "处理方法必须提供实现。"); continue; }
            bool valid = true;
            INamedTypeSymbol? message = null;
            bool hasState = false, hasContext = false, hasToken = false;
            var arguments = new List<string>();
            foreach (IParameterSymbol parameter in method.Parameters)
            {
                ITypeSymbol parameterType = parameter.Type;
                if (parameter.RefKind != RefKind.None)
                { Error(parameter, "处理方法参数不能使用 ref、out 或 in。"); valid = false; }
                else if (parameterType is INamedTypeSymbol named && IsMessage(named))
                {
                    if (message is not null) { Error(parameter, $"处理方法只能声明一个具体 {messageName} 参数。"); valid = false; }
                    else { message = named; arguments.Add("value"); }
                }
                else if (!intent && SymbolEqualityComparer.Default.Equals(parameterType, state))
                {
                    if (hasState) { Error(parameter, "Reduce 方法只能声明一个旧 State 参数。"); valid = false; }
                    else { hasState = true; arguments.Add("state"); }
                }
                else if (intent && parameterType is INamedTypeSymbol namedContext && contextDefinition is not null
                    && SymbolEqualityComparer.Default.Equals(namedContext.OriginalDefinition, contextDefinition))
                {
                    if (!SymbolEqualityComparer.Default.Equals(namedContext.TypeArguments[0], state))
                    { Error(parameter, $"上下文参数必须是 IIntentContext<{state.Name}>。"); valid = false; }
                    else if (hasContext) { Error(parameter, "Handle 方法只能声明一个上下文参数。"); valid = false; }
                    else { hasContext = true; arguments.Add("context"); }
                }
                else if (intent && SymbolEqualityComparer.Default.Equals(parameterType, tokenType))
                {
                    if (hasToken) { Error(parameter, "Handle 方法只能声明一个取消令牌参数。"); valid = false; }
                    else { hasToken = true; arguments.Add("cancellationToken"); }
                }
                else
                {
                    Error(parameter, intent
                        ? $"无法识别的参数“{parameter.Name}”：Handle 方法只能声明具体 Intent、IIntentContext<{state.Name}> 和 CancellationToken。"
                        : $"无法识别的参数“{parameter.Name}”：Reduce 方法只能声明旧 State 和具体 Mutation。");
                    valid = false;
                }
            }
            if (message is null) { Error(method, $"处理方法缺少具体 {messageName} 参数，无法推导分发类型。"); valid = false; }
            else if (registered.TryGetValue(message, out IMethodSymbol? first))
            { Error(method, $"同一 {messageName} 类型“{message.Name}”已由方法“{first.Name}”注册，不能重复注册。"); valid = false; }
            else registered.Add(message, method);
            ReturnKind kind = ReturnKind.ValueTask;
            if (intent)
            {
                ITypeSymbol returned = method.ReturnType;
                if (IsDirectRoute(attribute) && !IsNotification(message))
                {
                    var response = RequestResponse(message);
                    if (response is null || !SymbolEqualityComparer.Default.Equals(returned, compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1")?.Construct(response)))
                    { Error(method, "请求方法必须接收具体请求并返回对应的 ValueTask<TResponse>。"); valid = false; }
                    kind = ReturnKind.Response;
                }
                else if (returned.SpecialType == SpecialType.System_Void)
                {
                    if (method.IsAsync) { Error(method, "async void 无法让框架等待操作结束；请返回 Task 或 ValueTask。"); valid = false; }
                    kind = ReturnKind.Void;
                }
                else if (SymbolEqualityComparer.Default.Equals(returned, taskType)) kind = ReturnKind.Task;
                else if (SymbolEqualityComparer.Default.Equals(returned, valueTaskType)) kind = ReturnKind.ValueTask;
                else { Error(method, "Handle 方法只能返回 void、Task 或 ValueTask。"); valid = false; }
            }
            else
            {
                if (!method.IsStatic) { Error(method, "Reduce 方法必须为 static。"); valid = false; }
                if (!SymbolEqualityComparer.Default.Equals(method.ReturnType, state)) { Error(method, "Reduce 方法必须返回所属组件的 State。"); valid = false; }
            }
            if (valid) methods.Add(new Entry(method, message!, kind, arguments, policy, group));
        }
        if (marked == 0) Error(type, "没有可用的类型化处理方法。");
        string hint = type.ToDisplayString() + "." + entry + ".g.cs";
        if (errors.Count != 0) return new Result(hint, null, errors);
        var b = new StringBuilder("// <auto-generated />\n#nullable enable\n");
        if (!type.ContainingNamespace.IsGlobalNamespace) b.Append("namespace ").Append(type.ContainingNamespace.ToDisplayString()).AppendLine(";");
        b.AppendLine("/// <summary>类型化处理入口的生成实现。</summary>");
        b.Append(type.DeclaredAccessibility == Accessibility.Public ? "public" : "internal").Append(" partial class @").Append(type.Name).AppendLine("\n{");
        b.AppendLine("    /// <inheritdoc/>");
        // 先派生后基类，避免基类分支遮蔽更具体类型。
        var ordered = methods.OrderByDescending(m => Depth(m.Input)).ToArray();
        if (intent)
        {
            b.Append("    public override global::System.Threading.Tasks.ValueTask HandleAsync(").Append(S(input)).Append(" intent, global::MiKiNuo.Mvi.Runtime.MVI.Intent.IIntentContext<").Append(stateName).AppendLine("> context, global::System.Threading.CancellationToken cancellationToken)\n    {\n        cancellationToken.ThrowIfCancellationRequested();\n        switch (intent)\n        {");
            foreach (Entry m in ordered)
            {
                string call = "@" + m.Method.Name + "(" + string.Join(", ", m.Arguments) + ")";
                b.Append("            case ").Append(S(m.Input)).AppendLine(" value:");
                if (m.Kind == ReturnKind.Void) b.Append("                ").Append(call).AppendLine(";\n                return global::System.Threading.Tasks.ValueTask.CompletedTask;");
                else if (m.Kind == ReturnKind.Task) b.Append("                return new global::System.Threading.Tasks.ValueTask(").Append(call).AppendLine(");");
                else if (m.Kind == ReturnKind.Response) b.Append("                return ReplyAsync(context, ").Append(call).AppendLine(");");
                else b.Append("                return ").Append(call).AppendLine(";");
            }
            b.AppendLine("            default:\n                throw new global::System.ArgumentException(\"未注册的输入类型。\");");
            b.AppendLine("        }\n    }");
            if (ordered.Any(item => item.Policy != 0 || item.Group is not null))
            {
                const string policyType = "global::MiKiNuo.Mvi.Abstractions.MVI.Intent.MviConcurrency";
                b.AppendLine("    /// <inheritdoc/>");
                b.AppendLine($"    public override ({policyType} Policy, string? Group) GetConcurrency(global::System.Type intentType)");
                b.AppendLine("    {");
                foreach (var item in ordered)
                {
                    string literal = item.Group is null ? "null" : SymbolDisplay.FormatLiteral(item.Group, true);
                    b.AppendLine($"        if (typeof({S(item.Input)}).IsAssignableFrom(intentType)) return (({policyType}){item.Policy}, {literal});");
                }
                b.AppendLine("        return default;\n    }");
            }
            b.AppendLine("}");
        }
        else
        {
            b.Append("    public override ").Append(stateName).Append(" Reduce(").Append(stateName).Append(" state, ").Append(S(input)).AppendLine(" mutation) => mutation switch\n    {");
            foreach (Entry m in ordered)
                b.Append("        ").Append(S(m.Input)).Append(" value => @").Append(m.Method.Name).Append('(').Append(string.Join(", ", m.Arguments)).AppendLine("),");
            b.AppendLine("        _ => throw new global::System.ArgumentException(\"未注册的输入类型。\"),");
            b.AppendLine("    };\n}");
        }
        return new Result(hint, b.ToString(), errors);
    }
    private static int Depth(INamedTypeSymbol type) { int depth = 0; for (var c = type.BaseType; c is not null; c = c.BaseType) depth++; return depth; }
    internal static bool IsDirectRoute(AttributeData attribute) =>
        attribute.AttributeClass?.ToDisplayString() == "MiKiNuo.Mvi.Abstractions.MVI.Mediator.MviRouteHandlerAttribute";

    internal static ITypeSymbol? RequestResponse(INamedTypeSymbol? message) => message?.AllInterfaces.FirstOrDefault(contract =>
        contract.OriginalDefinition.ToDisplayString() == "MiKiNuo.Mvi.Abstractions.MVI.Mediator.IMviRequest<TResponse>")?.TypeArguments[0];

    internal static bool IsNotification(INamedTypeSymbol? message) => message?.AllInterfaces.Any(contract =>
        contract.ToDisplayString() == "MiKiNuo.Mvi.Abstractions.MVI.Mediator.IMviNotification") == true;

    private enum ReturnKind { Void, Task, ValueTask, Response }
    private sealed class Entry(IMethodSymbol method, INamedTypeSymbol input, ReturnKind kind, List<string> arguments, int policy, string? group)
    {
        internal IMethodSymbol Method = method;
        internal INamedTypeSymbol Input = input;
        internal ReturnKind Kind = kind;
        internal List<string> Arguments = arguments;
        internal int Policy = policy;
        internal string? Group = group;
    }
    private sealed class Result(string hint, string? source, List<Diagnostic> diagnostics)
    { internal string Hint = hint; internal string? Source = source; internal List<Diagnostic> Diagnostics = diagnostics; }
}
