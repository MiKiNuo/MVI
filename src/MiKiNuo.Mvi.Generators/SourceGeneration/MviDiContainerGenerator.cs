using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示泛型编译期 DI 容器源生成器。
/// 通过扫描 [DiService] 特性，
/// 为任意项目生成 DI 容器注册代码，不再硬编码特定程序集。
/// 分析阶段由嵌套类型 <see cref="Analysis"/> 负责，
/// 发射阶段由嵌套类型 <see cref="Emission"/> 负责，
/// 数据模型由 <see cref="Models"/> 承载（MviDiContainerGenerator.Models.cs）。
/// </summary>
[Generator]
public sealed partial class MviDiContainerGenerator : IIncrementalGenerator
{
    /// <summary>
    /// 初始化源生成器注册编译回调。
    /// </summary>
    /// <param name="context">增量生成器初始化上下文。</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<Models.DiServiceInfo> services = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "MiKiNuo.Mvi.Abstractions.DI.DiServiceAttribute",
                static (node, _) => node is TypeDeclarationSyntax,
                static (syntaxContext, _) => Analysis.ParseDiService((INamedTypeSymbol)syntaxContext.TargetSymbol))
            .Where(static service => service is not null)
            .Select(static (service, _) => service!)
            .WithTrackingName("MviDiServices");

        // 定向候选管线：只收集带基类/接口列表的类，替代逐次全编译类枚举（Reducer / ViewModel / Middleware 的候选来源）。
        IncrementalValuesProvider<INamedTypeSymbol> componentCandidates = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (syntaxContext, cancellationToken) =>
                    syntaxContext.SemanticModel.GetDeclaredSymbol(syntaxContext.Node, cancellationToken) as INamedTypeSymbol)
            .Where(static symbol => symbol is not null)
            .Select(static (symbol, _) => symbol!);

        var combined = services.Collect().Combine(componentCandidates.Collect()).Combine(context.CompilationProvider);
        context.RegisterSourceOutput(combined, static (productionContext, payload) =>
        {
            var ((discoveredServices, componentSymbols), compilation) = payload;
            var features = FeatureAnalysis.CollectFeatures(componentSymbols, productionContext);
            if (discoveredServices.IsDefaultOrEmpty && features.Count == 0) return;

            var compositions = CompositionAnalysis.CollectCompositions(features, compilation, productionContext);

            IReadOnlyList<Models.DiServiceInfo> serviceRegistrations = discoveredServices.IsDefaultOrEmpty
                ? System.Array.Empty<Models.DiServiceInfo>()
                : discoveredServices;
            Analysis.ValidateSingletonDependencies(serviceRegistrations, features, compilation, productionContext);

            string assemblyName = discoveredServices.IsDefaultOrEmpty
                ? compilation.AssemblyName ?? "GeneratedMviAssembly"
                : discoveredServices[0].AssemblyName;

            string source = Emission.GenerateContainerSource(
                assemblyName,
                serviceRegistrations,
                features,
                compositions);
            productionContext.AddSource(
                "GeneratedMviContainer.g.cs",
                SourceText.From(source, Encoding.UTF8));
        });
    }
}
