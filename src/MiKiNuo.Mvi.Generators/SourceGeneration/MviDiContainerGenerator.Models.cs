using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using MiKiNuo.Mvi.Abstractions.DI;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示 <see cref="MviDiContainerGenerator"/> 的数据模型部分。
/// </summary>
public sealed partial class MviDiContainerGenerator
{
    /// <summary>
    /// 表示 <see cref="MviDiContainerGenerator"/> 的数据模型集合。
    /// 与分析/发射逻辑解耦。
    /// </summary>
    internal static partial class Models
    {
        /// <summary>
        /// 表示发现的 DI 服务信息。
        /// 实现值相等：增量管线以此判断解析结果是否变化，无关编辑不应使下游失效。
        /// </summary>
        public sealed class DiServiceInfo : IEquatable<DiServiceInfo>
        {
            /// <summary>
            /// 初始化 DI 服务信息。
            /// </summary>
            /// <param name="assemblyName">目标程序集名称。</param>
            /// <param name="serviceTypeName">服务类型（完整限定名）。</param>
            /// <param name="implementationTypeName">实现类型（完整限定名）。</param>
            /// <param name="lifetime">生命周期。</param>
            /// <param name="namespace">类型所在命名空间（用于补全 using）。</param>
            /// <param name="implementationMetadataName">实现类型的元数据名，用于定位当前编译的注册声明。</param>
            /// <param name="constructorDependencyTypeNames">忽略可空引用标注的构造依赖类型名。</param>
            /// <param name="constructorParameterTypeNames">
            /// 构造参数类型完整限定名集合；实参表达式由发射端按解析接收方渲染，
            /// 同时供 <c>CreateWith</c> 反射式按参数实例化时做 <c>args[i] is T</c> 模式匹配。
            /// </param>
            public DiServiceInfo(
                string assemblyName,
                string serviceTypeName,
                string implementationTypeName,
                ServiceLifetime lifetime,
                string? @namespace,
                string implementationMetadataName,
                IReadOnlyList<string> constructorParameterTypeNames,
                IReadOnlyList<string> constructorDependencyTypeNames)
            {
                AssemblyName = assemblyName;
                ServiceTypeName = serviceTypeName;
                ImplementationTypeName = implementationTypeName;
                Lifetime = lifetime;
                Namespace = @namespace;
                ImplementationMetadataName = implementationMetadataName;
                ConstructorParameterTypeNames = constructorParameterTypeNames;
                ConstructorDependencyTypeNames = constructorDependencyTypeNames;
            }

            /// <summary>目标程序集名称。</summary>
            public string AssemblyName { get; }

            /// <summary>服务类型（完整限定名）。</summary>
            public string ServiceTypeName { get; }

            /// <summary>实现类型（完整限定名）。</summary>
            public string ImplementationTypeName { get; }

            /// <summary>类型所在命名空间。</summary>
            public string? Namespace { get; }

            /// <summary>生命周期。</summary>
            public ServiceLifetime Lifetime { get; }

            /// <summary>构造参数类型完整限定名集合（按构造函数参数顺序）。</summary>
            public IReadOnlyList<string> ConstructorParameterTypeNames { get; }

            /// <summary>实现类型的元数据名。</summary>
            public string ImplementationMetadataName { get; }

            /// <summary>用于依赖图匹配的构造参数类型名。</summary>
            public IReadOnlyList<string> ConstructorDependencyTypeNames { get; }

            /// <summary>按值比较两个服务信息（含构造参数类型序列）。</summary>
            /// <param name="other">另一个服务信息。</param>
            /// <returns>全部字段相等时为真。</returns>
            public bool Equals(DiServiceInfo? other)
            {
                return other is not null
                    && AssemblyName == other.AssemblyName
                    && ServiceTypeName == other.ServiceTypeName
                    && ImplementationTypeName == other.ImplementationTypeName
                    && Namespace == other.Namespace
                    && Lifetime == other.Lifetime
                    && ImplementationMetadataName == other.ImplementationMetadataName
                    && ConstructorParameterTypeNames.SequenceEqual(other.ConstructorParameterTypeNames)
                    && ConstructorDependencyTypeNames.SequenceEqual(other.ConstructorDependencyTypeNames);
            }

            /// <inheritdoc />
            public override bool Equals(object? obj)
            {
                return Equals(obj as DiServiceInfo);
            }

            /// <inheritdoc />
            public override int GetHashCode()
            {
                int hash = 17;
                hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(AssemblyName);
                hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(ServiceTypeName);
                hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(ImplementationTypeName);
                hash = (hash * 31) + (Namespace is null ? 0 : StringComparer.Ordinal.GetHashCode(Namespace));
                hash = (hash * 31) + (int)Lifetime;
                hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(ImplementationMetadataName);
                foreach (string parameterTypeName in ConstructorParameterTypeNames)
                {
                    hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(parameterTypeName);
                }

                foreach (string dependencyTypeName in ConstructorDependencyTypeNames)
                {
                    hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(dependencyTypeName);
                }

                return hash;
            }
        }
    }
}
