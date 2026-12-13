using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using MiKiNuo.Mvi.Generators.Diagnostics;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示 <see cref="MviDiContainerGenerator"/> 的组件树装配分析部分。
/// </summary>
public sealed partial class MviDiContainerGenerator
{
    /// <summary>
    /// 表示组合装配分析阶段：
    /// 从组件树发现请求处理器和通知接纳器。
    /// </summary>
    internal static class CompositionAnalysis
    {
        private const string ConsumesRequestAttributeName = "MiKiNuo.Mvi.Abstractions.MVI.Mediator.MviConsumesRequestAttribute";
        private const string MediatorInterfaceMetadataName = "MiKiNuo.Mvi.Runtime.MVI.Mediator.IMviMediator";
        private const string RequestInterfaceMetadataName =
            "MiKiNuo.Mvi.Abstractions.MVI.Mediator.IMviRequest`1";

        private static readonly DiagnosticDescriptor ConsumerInvalidRule = new(
            DiagnosticIdCatalog.MviCompositionConsumerInvalid,
            "组合消费方声明无效",
            "Feature Handler“{0}”的 MviConsumesRequest 必须指定实现 IMviRequest<TResponse> 的具体请求类型。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor RequestTypeUnknownRule = new(
            DiagnosticIdCatalog.MviCompositionRequestTypeUnknown,
            "中介者调用的请求类型无法静态确定",
            "无法确定此 SendAsync 调用的具体请求类型。请在 Feature Handler 上使用 MviConsumesRequest 声明具体契约。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor RouteAmbiguousRule = new(
            DiagnosticIdCatalog.MviCompositionRouteAmbiguous,
            "同一组件重复处理请求",
            "组合“{0}”内请求契约“{1}”在同一组件上重复注册。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor RouteMissingRule = new(
            DiagnosticIdCatalog.MviCompositionRouteMissing,
            "组合内请求契约缺少提供方",
            "组合“{0}”内请求契约“{1}”存在消费方但未找到提供方，请求将无路由可达。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor HandlerUnresolvedRule = new(
            DiagnosticIdCatalog.MviCompositionHandlerUnresolved,
            "组合成员处理器类型无法解析",
            "组合“{0}”的成员处理器“{1}”无法解析为符号，已跳过其路由与订阅接线。",
            "MviComposition", DiagnosticSeverity.Error, true);

        /// <summary>
        /// 收集全部组合装配模型。
        /// </summary>
        /// <param name="features">已发现的 Feature 装配模型集合。</param>
        /// <param name="compilation">当前编译对象。</param>
        /// <param name="context">源生成上下文。</param>
        /// <returns>组合装配模型集合。</returns>
        public static IReadOnlyList<Models.CompositionInfo> CollectCompositions(
            IReadOnlyList<Models.MviFeatureInfo> features,
            Compilation compilation,
            SourceProductionContext context)
        {
            List<Models.CompositionInfo> compositions = new();
            var nodes = features;
            var children = new Dictionary<Models.MviFeatureInfo, List<Models.MviFeatureInfo>>();
            var roots = new HashSet<Models.MviFeatureInfo>(nodes);
            foreach (var node in nodes)
            {
                children[node] = new();
                var attribute = node.Declaration!.GetAttributes().First(item => item.AttributeClass?.ToDisplayString() ==
                    "MiKiNuo.Mvi.Abstractions.DI.MviComponentAttribute");
                if (attribute.ConstructorArguments.Length != 1 || attribute.ConstructorArguments[0].Values.IsDefault) continue;
                foreach (var argument in attribute.ConstructorArguments[0].Values)
                {
                    var child = nodes.FirstOrDefault(candidate => SymbolEqualityComparer.Default.Equals(candidate.Declaration, argument.Value as INamedTypeSymbol));
                    if (child is null)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(FeatureAnalysis.Invalid, node.Declaration.Locations.FirstOrDefault(),
                            "子组件必须引用标记 MviComponent 的 ViewModel 或无界面 Handler：" + argument.Value));
                        continue;
                    }
                    children[node].Add(child);
                    roots.Remove(child);
                }
            }

            var visited = new HashSet<Models.MviFeatureInfo>();
            foreach (var root in nodes.Where(roots.Contains))
            {
                var members = new List<Models.CompositionMemberInfo>();
                var path = new HashSet<Models.MviFeatureInfo>();
                void Add(Models.MviFeatureInfo node, Models.CompositionMemberInfo? parent)
                {
                    if (!path.Add(node))
                    {
                        ReportCycle(node);
                        return;
                    }
                    visited.Add(node);
                    var member = new Models.CompositionMemberInfo(node, "node" + members.Count) { Parent = parent };
                    members.Add(member);
                    foreach (var child in children[node]) Add(child, member);
                    path.Remove(node);
                }
                Add(root, null);
                compositions.Add(Connect(root.Declaration!, members, compilation, context));
            }
            if (nodes.FirstOrDefault(node => !visited.Contains(node)) is { } cyclic) ReportCycle(cyclic);
            return compositions;

            void ReportCycle(Models.MviFeatureInfo node) => context.ReportDiagnostic(Diagnostic.Create(
                FeatureAnalysis.Invalid, node.Declaration!.Locations.FirstOrDefault(), "组件归属不能形成环，请检查子组件声明。"));
        }

        private static Models.CompositionInfo Connect(INamedTypeSymbol declaration, List<Models.CompositionMemberInfo> members,
            Compilation compilation, SourceProductionContext context)
        {
            List<RouteHandlerCandidate> routeHandlers = new();
            List<Models.CompositionSubscriptionInfo> subscriptions = new();
            HashSet<INamedTypeSymbol> consumers = new(SymbolEqualityComparer.Default);
            INamedTypeSymbol? requestInterface = compilation.GetTypeByMetadataName(RequestInterfaceMetadataName);

            foreach (Models.CompositionMemberInfo member in members)
            {
                if (member.Feature.Handler is null)
                {
                    continue;
                }

                INamedTypeSymbol? dispatcherSymbol = compilation.GetTypeByMetadataName(
                    member.Feature.Handler.TypeName.Replace("global::", string.Empty));
                if (dispatcherSymbol is null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        HandlerUnresolvedRule,
                        declaration.Locations.FirstOrDefault(),
                        declaration.Name,
                        member.Feature.Handler.TypeName));
                    continue;
                }

                foreach (var method in dispatcherSymbol.GetMembers().OfType<IMethodSymbol>())
                {
                    if (!method.GetAttributes().Any(MviMethodDispatch.IsDirectRoute)) continue;
                    foreach (var message in method.Parameters.Select(parameter => parameter.Type).OfType<INamedTypeSymbol>())
                    {
                        if (MviMethodDispatch.RequestResponse(message) is ITypeSymbol response)
                            routeHandlers.Add(new RouteHandlerCandidate(message, response, member));
                        else if (MviMethodDispatch.IsNotification(message))
                            subscriptions.Add(new Models.CompositionSubscriptionInfo(
                                message.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat), member));
                    }
                }
                if (requestInterface is not null)
                {
                    CollectConsumedRequests(dispatcherSymbol, compilation, requestInterface, context, consumers);
                }
            }

            var routes = BuildRoutes(routeHandlers, consumers, declaration, context);
            return new Models.CompositionInfo(
                declaration.Name,
                members,
                routes,
                subscriptions);
        }

        private static void CollectConsumedRequests(
            INamedTypeSymbol dispatcherSymbol,
            Compilation compilation,
            INamedTypeSymbol requestInterface,
            SourceProductionContext context,
            HashSet<INamedTypeSymbol> consumers)
        {
            HashSet<INamedTypeSymbol> consumedTypes = new(SymbolEqualityComparer.Default);
            foreach (AttributeData attribute in dispatcherSymbol.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != ConsumesRequestAttributeName)
                {
                    continue;
                }

                if (attribute.ConstructorArguments.Length == 1
                    && attribute.ConstructorArguments[0].Value is INamedTypeSymbol requestType
                    && IsConcreteRequest(requestType, requestInterface))
                {
                    consumedTypes.Add(requestType);
                }
                else
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        ConsumerInvalidRule,
                        attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                            ?? dispatcherSymbol.Locations.FirstOrDefault(),
                        dispatcherSymbol.Name));
                }
            }

            bool hasExplicitConsumers = consumedTypes.Count > 0;
            IMethodSymbol? mediatorSend = compilation.GetTypeByMetadataName(MediatorInterfaceMetadataName)?
                .GetMembers("SendAsync").OfType<IMethodSymbol>().FirstOrDefault(method =>
                    method.Parameters.Length == 2
                    && method.Parameters[0].Type is INamedTypeSymbol parameterType
                    && SymbolEqualityComparer.Default.Equals(parameterType.OriginalDefinition, requestInterface));
            if (mediatorSend is null)
            {
                consumers.UnionWith(consumedTypes);
                return;
            }
            foreach (SyntaxReference reference in dispatcherSymbol.DeclaringSyntaxReferences)
            {
                SemanticModel model = compilation.GetSemanticModel(reference.SyntaxTree);
                SyntaxNode root = reference.GetSyntax(context.CancellationToken);
                foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (!IsSendAsyncSyntax(invocation.Expression)
                        || model.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation call
                        || !IsMediatorSend(call, mediatorSend))
                    {
                        continue;
                    }

                    IOperation? request = call.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value;
                    while (request is IConversionOperation { IsImplicit: true } conversion)
                    {
                        request = conversion.Operand;
                    }

                    if (request?.Type is INamedTypeSymbol requestType && IsConcreteRequest(requestType, requestInterface))
                    {
                        consumedTypes.Add(requestType);
                    }
                    else if (!hasExplicitConsumers)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(RequestTypeUnknownRule, invocation.GetLocation()));
                    }
                }
            }

            consumers.UnionWith(consumedTypes);
        }

        private static bool IsSendAsyncSyntax(ExpressionSyntax expression)
        {
            return expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == "SendAsync",
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText == "SendAsync",
                _ => false,
            };
        }

        private static bool IsMediatorSend(IInvocationOperation call, IMethodSymbol mediatorSend)
        {
            IMethodSymbol target = call.TargetMethod;
            if (SymbolEqualityComparer.Default.Equals(target.OriginalDefinition, mediatorSend))
            {
                return true;
            }

            INamedTypeSymbol receiver = call.Instance?.Type as INamedTypeSymbol ?? target.ContainingType;
            IMethodSymbol? implementation = receiver.FindImplementationForInterfaceMember(mediatorSend) as IMethodSymbol;
            for (IMethodSymbol? method = target; method is not null; method = method.OverriddenMethod)
            {
                if (SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, implementation?.OriginalDefinition))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsConcreteRequest(INamedTypeSymbol type, INamedTypeSymbol requestInterface)
        {
            return (type.TypeKind is TypeKind.Class or TypeKind.Struct)
                && !type.IsAbstract
                && IsClosedType(type)
                && type.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, requestInterface));
        }

        private static bool IsClosedType(ITypeSymbol type)
        {
            return type switch
            {
                ITypeParameterSymbol => false,
                IArrayTypeSymbol array => IsClosedType(array.ElementType),
                INamedTypeSymbol named => !named.IsUnboundGenericType
                    && (named.ContainingType is null || IsClosedType(named.ContainingType))
                    && named.TypeArguments.All(IsClosedType),
                _ => true,
            };
        }

        private static List<Models.CompositionRouteInfo> BuildRoutes(
            List<RouteHandlerCandidate> routeHandlers,
            HashSet<INamedTypeSymbol> consumers,
            INamedTypeSymbol declaration,
            SourceProductionContext context)
        {
            List<Models.CompositionRouteInfo> routes = new();
            foreach (var candidate in routeHandlers) consumers.Remove(candidate.RequestType);
            foreach (var missing in consumers)
                context.ReportDiagnostic(Diagnostic.Create(RouteMissingRule, declaration.Locations.FirstOrDefault(),
                    declaration.Name, missing.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat)));

            foreach (var providers in routeHandlers.GroupBy(candidate => candidate.RequestType, SymbolEqualityComparer.Default))
            {
                string contractTypeName = providers.Key!.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat);
                foreach (var group in providers.GroupBy(provider => provider.Member))
                {
                    if (group.Count() > 1)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(RouteAmbiguousRule,
                            declaration.Locations.FirstOrDefault(), declaration.Name, contractTypeName));
                        continue;
                    }
                    var provider = group.Single();
                    routes.Add(new Models.CompositionRouteInfo(contractTypeName,
                        provider.ResponseType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat),
                        provider.Member));
                }
            }
            return routes;
        }

        private sealed class RouteHandlerCandidate
        {
            public RouteHandlerCandidate(
                INamedTypeSymbol requestType,
                ITypeSymbol responseType,
                Models.CompositionMemberInfo member)
            {
                RequestType = requestType;
                ResponseType = responseType;
                Member = member;
            }

            public INamedTypeSymbol RequestType { get; }

            public ITypeSymbol ResponseType { get; }

            public Models.CompositionMemberInfo Member { get; }
        }
    }
}
