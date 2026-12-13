using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using MiKiNuo.Mvi.Generators.Diagnostics;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示 <see cref="MviDiContainerGenerator"/> 的 [MviComposition] 组合装配分析部分。
/// </summary>
public sealed partial class MviDiContainerGenerator
{
    /// <summary>
    /// 表示组合装配分析阶段：
    /// 从标记 [MviComposition] 的声明类出发，解析成员 Feature，
    /// 发现路由处理器与通知接纳器，并按唯一提供方规则推导请求绑定。
    /// </summary>
    internal static class CompositionAnalysis
    {
        private const string CompositionAttributeMetadataName =
            "MiKiNuo.Mvi.Abstractions.DI.MviCompositionAttribute";

        private const string RouteHandlerAttributeName =
            "MiKiNuo.Mvi.Abstractions.MVI.Mediator.MviRouteHandlerAttribute";

        private const string NotificationAcceptorAttributeName =
            "MiKiNuo.Mvi.Abstractions.MVI.Mediator.MviNotificationAcceptorAttribute";

        private const string ConsumesRequestAttributeName = "MiKiNuo.Mvi.Abstractions.MVI.Mediator.MviConsumesRequestAttribute";
        private const string MediatorInterfaceMetadataName = "MiKiNuo.Mvi.Runtime.MVI.Mediator.IMviMediator";
        private const string RequestInterfaceMetadataName =
            "MiKiNuo.Mvi.Abstractions.MVI.Mediator.IMviRequest`1";

        private const string ValueTaskMetadataName =
            "System.Threading.Tasks.ValueTask<TResult>";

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
            "组合内请求契约存在多个提供方",
            "组合“{0}”内请求契约“{1}”存在多个提供方，拒绝自动绑定。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor RouteMissingRule = new(
            DiagnosticIdCatalog.MviCompositionRouteMissing,
            "组合内请求契约缺少提供方",
            "组合“{0}”内请求契约“{1}”存在消费方但未找到提供方，请求将无路由可达。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor HandlerInvalidRule = new(
            DiagnosticIdCatalog.MviCompositionHandlerInvalid,
            "组合接线方法签名或可见性非法",
            "组合接线方法“{0}”非法：路由处理器须为 (TRequest, CancellationToken) => ValueTask<TResponse>，接纳器须为 (TNotification) => void，可见性为 internal 或 public。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor NotPartialRule = new(
            DiagnosticIdCatalog.MviCompositionNotPartial,
            "组合声明类未标记 partial 修饰符",
            "组合声明类“{0}”必须标记 partial 修饰符，否则源生成器无法 emit 组合句柄。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor MemberUnknownRule = new(
            DiagnosticIdCatalog.MviCompositionMemberUnknown,
            "组合成员不是已发现的 Feature",
            "组合“{0}”的成员“{1}”不是已发现的 [MviFeature] Handler（或缺少匹配 ViewModel），已跳过该成员。",
            "MviComposition", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor HandlerUnresolvedRule = new(
            DiagnosticIdCatalog.MviCompositionHandlerUnresolved,
            "组合成员处理器类型无法解析",
            "组合“{0}”的成员处理器“{1}”无法解析为符号，已跳过其路由与订阅接线。",
            "MviComposition", DiagnosticSeverity.Error, true);

        /// <summary>
        /// 收集全部组合装配模型。
        /// </summary>
        /// <param name="declarationSymbols">标记 [MviComposition] 的声明类符号集合。</param>
        /// <param name="features">已发现的 Feature 装配模型集合。</param>
        /// <param name="compilation">当前编译对象。</param>
        /// <param name="context">源生成上下文。</param>
        /// <returns>组合装配模型集合。</returns>
        public static IReadOnlyList<Models.CompositionInfo> CollectCompositions(
            IEnumerable<INamedTypeSymbol> declarationSymbols,
            IReadOnlyList<Models.MviFeatureInfo> features,
            Compilation compilation,
            SourceProductionContext context)
        {
            List<Models.CompositionInfo> compositions = new();
            HashSet<INamedTypeSymbol> seen = new(SymbolEqualityComparer.Default);
            foreach (INamedTypeSymbol declaration in declarationSymbols)
            {
                if (!seen.Add(declaration))
                {
                    continue;
                }

                Models.CompositionInfo? composition = CollectComposition(
                    declaration,
                    features,
                    compilation,
                    context);
                if (composition is not null)
                {
                    compositions.Add(composition);
                }
            }

            var nodes = features.Where(feature => feature.Declaration is not null).ToArray();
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
                    var member = new Models.CompositionMemberInfo(node, "node" + members.Count, node.FeatureName) { Parent = parent };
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

        private static Models.CompositionInfo? CollectComposition(
            INamedTypeSymbol declaration,
            IReadOnlyList<Models.MviFeatureInfo> features,
            Compilation compilation,
            SourceProductionContext context)
        {
            AttributeData? compositionAttribute = declaration.GetAttributes().FirstOrDefault(candidate =>
                candidate.AttributeClass?.ToDisplayString() == CompositionAttributeMetadataName);
            if (compositionAttribute is null
                || compositionAttribute.ConstructorArguments.Length != 1
                || compositionAttribute.ConstructorArguments[0].Values.IsDefaultOrEmpty)
            {
                return null;
            }

            bool isPartial = declaration.DeclaringSyntaxReferences
                .Select(reference => reference.GetSyntax(context.CancellationToken))
                .OfType<ClassDeclarationSyntax>()
                .Any(syntax => syntax.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PartialKeyword)));
            if (!isPartial)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    NotPartialRule,
                    declaration.Locations.FirstOrDefault(),
                    declaration.Name));
                return null;
            }

            List<Models.CompositionMemberInfo> members = new();
            HashSet<string> usedVariableNames = new(System.StringComparer.Ordinal);
            HashSet<string> usedPropertyNames = new(System.StringComparer.Ordinal);
            foreach (TypedConstant memberConstant in compositionAttribute.ConstructorArguments[0].Values)
            {
                if (memberConstant.Value is not INamedTypeSymbol reducerType)
                {
                    continue;
                }

                string reducerTypeName = reducerType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat);
                Models.MviFeatureInfo? feature = features.FirstOrDefault(candidate =>
                    candidate.Handler.TypeName == reducerTypeName);
                if (feature?.Declaration is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(FeatureAnalysis.Invalid, declaration.Locations.FirstOrDefault(),
                        "MviComponent 不能再由 MviComposition 组合，请从旧清单中移除 " + reducerType.Name));
                    continue;
                }
                if (feature is null || feature.ViewModel is null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        MemberUnknownRule,
                        declaration.Locations.FirstOrDefault(),
                        declaration.Name,
                        reducerType.ToDisplayString()));
                    continue;
                }

                members.Add(new Models.CompositionMemberInfo(
                    feature,
                    DeduplicateName(ToCamelCase(feature.FeatureName), usedVariableNames),
                    DeduplicateName(feature.FeatureName, usedPropertyNames)));
            }

            if (members.Count == 0)
            {
                return null;
            }

            return Connect(declaration, members, compilation, context);
        }

        private static Models.CompositionInfo Connect(INamedTypeSymbol declaration, List<Models.CompositionMemberInfo> members,
            Compilation compilation, SourceProductionContext context)
        {
            List<RouteHandlerCandidate> routeHandlers = new();
            List<Models.CompositionSubscriptionInfo> subscriptions = new();
            List<(Models.CompositionMemberInfo Member, INamedTypeSymbol RequestType)> consumers = new();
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

                CollectDispatcherDeclarations(member, dispatcherSymbol, routeHandlers, subscriptions, context);
                if (member.Feature.Declaration is null && requestInterface is not null)
                {
                    CollectConsumedRequests(member, dispatcherSymbol, compilation, requestInterface, context, consumers);
                }
            }

            var routes = members[0].Feature.Declaration is not null
                ? routeHandlers.Select(provider => new Models.CompositionRouteInfo(
                    provider.RequestType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat),
                    provider.ResponseType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat),
                    provider.Member, provider.HandlerMethodName, new List<Models.CompositionMemberInfo>())).ToList()
                : BuildRoutes(
                routeHandlers,
                consumers,
                declaration,
                context);
            return new Models.CompositionInfo(
                declaration.Name,
                declaration.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat),
                declaration.ContainingNamespace.IsGlobalNamespace ? string.Empty : declaration.ContainingNamespace.ToDisplayString(),
                members,
                routes,
                subscriptions);
        }

        private static void CollectDispatcherDeclarations(
            Models.CompositionMemberInfo member,
            INamedTypeSymbol dispatcherSymbol,
            List<RouteHandlerCandidate> routeHandlers,
            List<Models.CompositionSubscriptionInfo> subscriptions,
            SourceProductionContext context)
        {
            foreach (IMethodSymbol method in dispatcherSymbol.GetMembers().OfType<IMethodSymbol>())
            {
                foreach (AttributeData attribute in method.GetAttributes())
                {
                    string? attributeName = attribute.AttributeClass?.ToDisplayString();
                    if (MviMethodDispatch.IsDirectRoute(attribute))
                    {
                        foreach (var message in method.Parameters.Select(parameter => parameter.Type).OfType<INamedTypeSymbol>())
                        {
                            if (MviMethodDispatch.RequestResponse(message) is ITypeSymbol response)
                                routeHandlers.Add(new RouteHandlerCandidate(message, response, member, "DispatchRequestAsync"));
                            else if (MviMethodDispatch.IsNotification(message))
                                subscriptions.Add(new Models.CompositionSubscriptionInfo(
                                    message.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat), member, "AcceptNotification"));
                        }
                    }
                    else if (attributeName == RouteHandlerAttributeName
                        && attribute.ConstructorArguments.Length == 1
                        && attribute.ConstructorArguments[0].Value is INamedTypeSymbol requestType)
                    {
                        if (!IsValidRouteHandler(method, requestType, out INamedTypeSymbol? responseType))
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                HandlerInvalidRule,
                                method.Locations.FirstOrDefault(),
                                method.Name));
                            continue;
                        }

                        routeHandlers.Add(new RouteHandlerCandidate(
                            requestType,
                            responseType!,
                            member,
                            method.Name));
                    }
                    else if (attributeName == NotificationAcceptorAttributeName
                        && attribute.ConstructorArguments.Length == 1
                        && attribute.ConstructorArguments[0].Value is INamedTypeSymbol notificationType)
                    {
                        if (!IsValidNotificationAcceptor(method, notificationType))
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                HandlerInvalidRule,
                                method.Locations.FirstOrDefault(),
                                method.Name));
                            continue;
                        }

                        subscriptions.Add(new Models.CompositionSubscriptionInfo(
                            notificationType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat),
                            member,
                            method.Name));
                    }
                }
            }
        }

        private static bool IsValidRouteHandler(
            IMethodSymbol method,
            INamedTypeSymbol requestType,
            out INamedTypeSymbol? responseType)
        {
            responseType = null;
            if (!IsExternallyCallable(method)
                || method.Parameters.Length != 2
                || !method.Parameters[0].Type.Equals(requestType, SymbolEqualityComparer.Default)
                || method.Parameters[1].Type.ToDisplayString() != "System.Threading.CancellationToken")
            {
                return false;
            }

            return TryGetResponseType(method, out responseType);
        }

        private static bool IsValidNotificationAcceptor(IMethodSymbol method, INamedTypeSymbol notificationType)
        {
            return IsExternallyCallable(method)
                && method.ReturnsVoid
                && method.Parameters.Length == 1
                && method.Parameters[0].Type.Equals(notificationType, SymbolEqualityComparer.Default);
        }

        private static bool IsExternallyCallable(IMethodSymbol method)
        {
            return method.DeclaredAccessibility == Accessibility.Internal
                || method.DeclaredAccessibility == Accessibility.Public;
        }

        private static bool TryGetResponseType(IMethodSymbol method, out INamedTypeSymbol? responseType)
        {
            responseType = null;
            if (method.ReturnType is not INamedTypeSymbol returnType
                || returnType.OriginalDefinition.ToDisplayString() != ValueTaskMetadataName
                || returnType.TypeArguments.Length != 1
                || returnType.TypeArguments[0] is not INamedTypeSymbol namedResponse)
            {
                return false;
            }

            responseType = namedResponse;
            return true;
        }

        private static void CollectConsumedRequests(
            Models.CompositionMemberInfo member,
            INamedTypeSymbol dispatcherSymbol,
            Compilation compilation,
            INamedTypeSymbol requestInterface,
            SourceProductionContext context,
            List<(Models.CompositionMemberInfo Member, INamedTypeSymbol RequestType)> consumers)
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
                    AddConsumer(requestType);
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
                        AddConsumer(requestType);
                    }
                    else if (!hasExplicitConsumers)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(RequestTypeUnknownRule, invocation.GetLocation()));
                    }
                }
            }

            void AddConsumer(INamedTypeSymbol requestType)
            {
                if (consumedTypes.Add(requestType))
                {
                    consumers.Add((member, requestType));
                }
            }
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
            List<(Models.CompositionMemberInfo Member, INamedTypeSymbol RequestType)> consumers,
            INamedTypeSymbol declaration,
            SourceProductionContext context)
        {
            List<Models.CompositionRouteInfo> routes = new();
            List<INamedTypeSymbol> contractTypes = new();
            foreach (RouteHandlerCandidate candidate in routeHandlers)
            {
                if (!contractTypes.Any(existing => existing.Equals(candidate.RequestType, SymbolEqualityComparer.Default)))
                {
                    contractTypes.Add(candidate.RequestType);
                }
            }

            foreach ((Models.CompositionMemberInfo _, INamedTypeSymbol requestType) in consumers)
            {
                if (!contractTypes.Any(existing => existing.Equals(requestType, SymbolEqualityComparer.Default)))
                {
                    contractTypes.Add(requestType);
                }
            }

            foreach (INamedTypeSymbol contractType in contractTypes)
            {
                List<RouteHandlerCandidate> providers = routeHandlers
                    .Where(candidate => candidate.RequestType.Equals(contractType, SymbolEqualityComparer.Default))
                    .ToList();
                List<Models.CompositionMemberInfo> contractConsumers = consumers
                    .Where(consumer => consumer.RequestType.Equals(contractType, SymbolEqualityComparer.Default))
                    .Select(consumer => consumer.Member)
                    .ToList();
                string contractTypeName = contractType.ToDisplayString(
                    GeneratorSyntaxHelpers.FullyQualifiedNullableFormat);

                if (providers.Count > 1)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        RouteAmbiguousRule,
                        declaration.Locations.FirstOrDefault(),
                        declaration.Name,
                        contractTypeName));
                    continue;
                }

                if (providers.Count == 0)
                {
                    if (contractConsumers.Count > 0)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            RouteMissingRule,
                            declaration.Locations.FirstOrDefault(),
                            declaration.Name,
                            contractTypeName));
                    }

                    continue;
                }

                RouteHandlerCandidate provider = providers[0];
                routes.Add(new Models.CompositionRouteInfo(
                    contractTypeName,
                    provider.ResponseType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat),
                    provider.Member,
                    provider.HandlerMethodName,
                    contractConsumers
                        .Where(consumer => !ReferenceEquals(consumer, provider.Member))
                        .ToList()));
            }

            return routes;
        }

        private static string ToCamelCase(string name)
        {
            return name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);
        }

        private static string DeduplicateName(string baseName, HashSet<string> usedNames)
        {
            string candidate = baseName;
            int suffix = 2;
            while (!usedNames.Add(candidate))
            {
                candidate = baseName + suffix;
                suffix++;
            }

            return candidate;
        }

        private sealed class RouteHandlerCandidate
        {
            public RouteHandlerCandidate(
                INamedTypeSymbol requestType,
                ITypeSymbol responseType,
                Models.CompositionMemberInfo member,
                string handlerMethodName)
            {
                RequestType = requestType;
                ResponseType = responseType;
                Member = member;
                HandlerMethodName = handlerMethodName;
            }

            public INamedTypeSymbol RequestType { get; }

            public ITypeSymbol ResponseType { get; }

            public Models.CompositionMemberInfo Member { get; }

            public string HandlerMethodName { get; }
        }
    }
}
