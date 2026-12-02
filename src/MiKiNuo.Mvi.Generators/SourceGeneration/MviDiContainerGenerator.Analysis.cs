using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using MiKiNuo.Mvi.Abstractions.DI;
using MiKiNuo.Mvi.Generators.Diagnostics;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示 <see cref="MviDiContainerGenerator"/> 的 DiService 发现部分。
/// </summary>
public sealed partial class MviDiContainerGenerator
{
    /// <summary>
    /// 表示 <see cref="MviDiContainerGenerator"/> 的分析阶段：
    /// 从 <see cref="INamedTypeSymbol"/> 中提取 [DiService] 特性，转换为 <see cref="Models.DiServiceInfo"/>。
    /// </summary>
    internal static partial class Analysis
    {
        private static readonly DiagnosticDescriptor SingletonCapturesInstanceRule = new(
            DiagnosticIdCatalog.MviDiSingletonCapturesInstance,
            "容器单例捕获作用域或 Feature 实例依赖",
            "容器单例不能捕获作用域或 Feature 实例依赖：{0}。",
            "MviDi", DiagnosticSeverity.Error, true);

        /// <summary>
        /// 将单个标记 [DiService] 的类型解析为生成模型。
        /// </summary>
        /// <param name="classSymbol">类型符号。</param>
        /// <returns>DI 服务信息；特性缺失时返回 <c>null</c>。</returns>
        public static Models.DiServiceInfo? ParseDiService(INamedTypeSymbol classSymbol)
        {
            AttributeData? attr = GeneratorSyntaxHelpers.FindAttribute(classSymbol, "DiService");
            if (attr is null)
            {
                return null;
            }

            string serviceTypeName = classSymbol.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat);
            string implementationTypeName = classSymbol.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat);
            ServiceLifetime lifetime = ServiceLifetime.Singleton;
            string? @namespace = classSymbol.ContainingNamespace?.ToDisplayString();

            if (attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is int lifetimeValue)
            {
                lifetime = (ServiceLifetime)lifetimeValue;
            }

            foreach (KeyValuePair<string, TypedConstant> namedArgument in attr.NamedArguments)
            {
                if (namedArgument.Key == "ServiceType"
                    && namedArgument.Value.Value is INamedTypeSymbol serviceType)
                {
                    serviceTypeName = serviceType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat);
                }
            }

            IMethodSymbol? constructor = SelectConstructor(classSymbol, honorDiConstructorAttribute: true);
            IReadOnlyList<string> constructorParameterTypeNames = FormatConstructorParameters(constructor, stripTopLevelNullableAnnotation: false);

            return new Models.DiServiceInfo(
                classSymbol.ContainingAssembly.Name,
                serviceTypeName,
                implementationTypeName,
                lifetime,
                @namespace,
                GetMetadataName(classSymbol),
                constructorParameterTypeNames,
                constructor?.Parameters.Select(parameter => parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray()
                    ?? System.Array.Empty<string>());
        }

        /// <summary>在发射前检查容器单例对作用域和 Feature 实例的捕获。</summary>
        public static void ValidateSingletonDependencies(
            IReadOnlyList<Models.DiServiceInfo> services,
            IReadOnlyList<Models.MviFeatureInfo> features,
            Compilation compilation,
            SourceProductionContext context)
        {
            HashSet<string> instanceTypes = new(System.StringComparer.Ordinal)
            {
                "global::MiKiNuo.Mvi.Runtime.MVI.Mediator.IMviMediator",
                "global::MiKiNuo.Mvi.Runtime.MVI.Mediator.MviMediatorEndpoint",
                "global::MiKiNuo.Mvi.Runtime.DI.IMviScope",
                "global::MiKiNuo.Mvi.Runtime.DI.IMviResolver",
            };
            foreach (Models.MviFeatureInfo feature in features)
            {
                instanceTypes.Add(feature.StoreTypeName);
                instanceTypes.Add(feature.Reducer.TypeName);
                instanceTypes.Add(feature.Handler.TypeName);
                if (feature.ViewModel is not null)
                {
                    instanceTypes.Add(feature.ViewModel.TypeName);
                }

                foreach (Models.FeatureComponentInfo middleware in feature.Middlewares)
                {
                    instanceTypes.Add(middleware.TypeName);
                }
            }

            // 与工厂表一致，依赖解析采用每个契约的首个注册。
            Dictionary<string, Models.DiServiceInfo> registrations = services
                .GroupBy(service => service.ServiceTypeName, System.StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), System.StringComparer.Ordinal);
            foreach (Models.DiServiceInfo service in registrations.Values)
            {
                if (service.Lifetime != ServiceLifetime.Singleton)
                {
                    continue;
                }

                List<string> path = new() { service.ServiceTypeName };
                HashSet<string> visited = new(System.StringComparer.Ordinal) { service.ServiceTypeName };
                if (service.ConstructorDependencyTypeNames.Any(FindCaptiveDependency))
                {
                    INamedTypeSymbol? implementation = compilation.Assembly.GetTypeByMetadataName(service.ImplementationMetadataName);
                    Location? location = implementation is null ? null : GeneratorSyntaxHelpers.FindAttribute(implementation, "DiService")
                        ?.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(
                        SingletonCapturesInstanceRule,
                        location ?? implementation?.Locations.FirstOrDefault(),
                        string.Join(" -> ", path)));
                }

                bool FindCaptiveDependency(string dependency)
                {
                    path.Add(dependency);
                    if (instanceTypes.Contains(dependency))
                    {
                        return true;
                    }

                    if (visited.Add(dependency) && registrations.TryGetValue(dependency, out Models.DiServiceInfo? registration)
                        && (registration.Lifetime == ServiceLifetime.Scoped || registration.ConstructorDependencyTypeNames.Any(FindCaptiveDependency)))
                    {
                        return true;
                    }

                    path.RemoveAt(path.Count - 1);
                    return false;
                }
            }
        }

        private static string GetMetadataName(INamedTypeSymbol type)
        {
            if (type.ContainingType is INamedTypeSymbol containingType)
            {
                return GetMetadataName(containingType) + "+" + type.MetadataName;
            }

            return type.ContainingNamespace.IsGlobalNamespace
                ? type.MetadataName
                : type.ContainingNamespace.ToDisplayString() + "." + type.MetadataName;
        }

        /// <summary>
        /// 构造依赖事实的共享构建：选择构造函数并记录参数类型的完整限定名。
        /// 普通 DI 服务传入 <paramref name="honorDiConstructorAttribute"/> 为真，优先使用
        /// <c>[DiConstructor]</c> 标记的构造函数；Feature 组件传入为假，仅挑选参数数量最多的公共构造函数。
        /// <paramref name="stripTopLevelNullableAnnotation"/> 为真时移除参数类型的顶层可空注解
        /// （Feature 组件策略：实例服务表按去注解后的类型解析）。
        /// 实参表达式由发射端按解析接收方（容器 / 作用域 / 实例服务表）渲染；
        /// 参数类型名同时供 <c>CreateWith</c> 做 <c>args[i] is T</c> 模式匹配。
        /// </summary>
        /// <param name="classSymbol">实现类符号。</param>
        /// <param name="honorDiConstructorAttribute">是否优先采用 <c>[DiConstructor]</c> 标记的构造函数。</param>
        /// <param name="stripTopLevelNullableAnnotation">是否移除参数类型的顶层可空注解。</param>
        /// <returns>参数类型完整限定名列表（按构造函数参数顺序）；无可用构造函数时为空。</returns>
        internal static IReadOnlyList<string> BuildConstructorParameterTypeNames(
            INamedTypeSymbol classSymbol,
            bool honorDiConstructorAttribute,
            bool stripTopLevelNullableAnnotation)
        {
            return FormatConstructorParameters(SelectConstructor(classSymbol, honorDiConstructorAttribute), stripTopLevelNullableAnnotation);
        }

        private static IMethodSymbol? SelectConstructor(INamedTypeSymbol classSymbol, bool honorDiConstructorAttribute)
        {
            IMethodSymbol? selected = null;

            if (honorDiConstructorAttribute)
            {
                selected = classSymbol.Constructors
                    .FirstOrDefault(static constructor =>
                        GeneratorSyntaxHelpers.FindAttribute(constructor, "DiConstructor") is not null);
            }

            return selected ?? classSymbol.Constructors
                .Where(static constructor => constructor.DeclaredAccessibility == Accessibility.Public)
                .OrderByDescending(static constructor => constructor.Parameters.Length)
                .FirstOrDefault();
        }

        private static IReadOnlyList<string> FormatConstructorParameters(IMethodSymbol? selected, bool stripTopLevelNullableAnnotation)
        {
            if (selected is null || selected.Parameters.Length == 0)
            {
                return System.Array.Empty<string>();
            }

            List<string> parameterTypeNames = new(selected.Parameters.Length);
            foreach (IParameterSymbol parameter in selected.Parameters)
            {
                ITypeSymbol parameterType = parameter.Type;
                if (stripTopLevelNullableAnnotation
                    && parameterType.NullableAnnotation == NullableAnnotation.Annotated)
                {
                    parameterType = parameterType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                }

                parameterTypeNames.Add(parameterType.ToDisplayString(GeneratorSyntaxHelpers.FullyQualifiedNullableFormat));
            }

            return parameterTypeNames;
        }
    }
}
