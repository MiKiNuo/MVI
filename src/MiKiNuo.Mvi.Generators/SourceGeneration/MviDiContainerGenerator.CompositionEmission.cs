using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MiKiNuo.Mvi.Generators.SourceGeneration;

/// <summary>
/// 表示 <see cref="MviDiContainerGenerator"/> 的组合装配发射部分。
/// </summary>
public sealed partial class MviDiContainerGenerator
{
    internal static partial class Emission
    {
        private const string CompositionScopeTypeName =
            "global::MiKiNuo.Mvi.Runtime.MVI.Mediator.MviCompositionScope";

        private const string MediatorEndpointTypeName =
            "global::MiKiNuo.Mvi.Runtime.MVI.Mediator.MviMediatorEndpoint";

        private const string FeatureInstanceTypeName =
            "global::MiKiNuo.Mvi.Runtime.MVI.Composition.MviFeatureInstance";

        /// <summary>
        /// 发射组合构建器方法（容器类内部，须位于实例工厂之后）。
        /// </summary>
        /// <param name="builder">代码缓冲。</param>
        /// <param name="compositions">组合装配模型集合。</param>
        public static void EmitCompositionBuilders(
            StringBuilder builder,
            IReadOnlyList<Models.CompositionInfo> compositions)
        {
            foreach (Models.CompositionInfo composition in compositions)
            {
                var root = composition.Members[0].Feature;
                bool tree = root.Declaration is not null;
                string result = tree ? "global::MiKiNuo.Mvi.Runtime.MVI.Composition.IMviComponent" +
                    (root.ViewModel is null ? "" : "<" + root.ViewModel.TypeName + ">") : composition.TypeName;
                builder.AppendLine("    /// <summary>");
                builder.AppendLine("    /// 创建 " + composition.Name + " 组合：组合范围、成员实例与通信接线一次完成。");
                builder.AppendLine("    /// </summary>");
                builder.AppendLine("    /// <returns>接线完成的组合句柄。</returns>");
                builder.AppendLine("    public async global::System.Threading.Tasks.ValueTask<" + result + "> Create"
                    + (tree ? root.FeatureName + "Component" : composition.Name) + "Async()");
                builder.AppendLine("    {");
                builder.AppendLine("        " + CompositionScopeTypeName + " scope = new();");
                if (tree)
                {
                    EmitTree(builder, composition, result);
                    continue;
                }
                builder.AppendLine("        global::System.Collections.Generic.List<" + FeatureInstanceTypeName + "> created = new();");
                builder.AppendLine("        try");
                builder.AppendLine("        {");

                foreach (Models.CompositionMemberInfo member in composition.Members)
                {
                    string variableName = member.VariableName;
                    builder.AppendLine("            " + MediatorEndpointTypeName + " " + variableName
                        + "Endpoint = scope.CreateEndpoint(global::System.Guid.NewGuid());");
                    builder.AppendLine("            var (" + variableName + ", " + variableName + "Services) =");
                    builder.AppendLine("                await " + member.Feature.InstanceCoreMethodName + "("
                        + variableName + "Endpoint, " + member.Feature.StateTypeName + ".Initial).ConfigureAwait(false);");
                    builder.AppendLine("            created.Add(" + variableName + ");");
                }

                foreach (Models.CompositionRouteInfo route in composition.Routes)
                {
                    builder.AppendLine("            scope.Register<" + route.RequestTypeName + ", " + route.ResponseTypeName + ">("
                        + route.Provider.VariableName + "Endpoint.InstanceId,");
                    builder.AppendLine("                (request, token) => " + route.Provider.VariableName + "Services.Resolve<"
                        + route.Provider.Feature.Handler!.TypeName + ">()." + route.HandlerMethodName + "(request, token));");
                    foreach (Models.CompositionMemberInfo consumer in route.Consumers)
                    {
                        builder.AppendLine("            scope.Bind<" + route.RequestTypeName + ">("
                            + consumer.VariableName + "Endpoint.InstanceId, " + route.Provider.VariableName + "Endpoint.InstanceId);");
                    }
                }

                foreach (Models.CompositionSubscriptionInfo subscription in composition.Subscriptions)
                {
                    builder.AppendLine("            scope.Subscribe<" + subscription.NotificationTypeName + ">("
                        + subscription.Subscriber.VariableName + "Endpoint.InstanceId,");
                    builder.AppendLine("                notification => " + subscription.Subscriber.VariableName + "Services.Resolve<"
                        + subscription.Subscriber.Feature.Handler!.TypeName + ">()." + subscription.AcceptorMethodName + "(notification));");
                }

                builder.AppendLine("            return new " + composition.TypeName + "(scope, "
                    + string.Join(", ", composition.Members.Select(member => member.VariableName)) + ");");
                builder.AppendLine("        }");
                builder.AppendLine("        catch (global::System.Exception failure)");
                builder.AppendLine("        {");
                builder.AppendLine("            global::System.Exception? cleanupFailure = null;");
                builder.AppendLine("            try");
                builder.AppendLine("            {");
                builder.AppendLine("                await " + composition.TypeName + ".DisposeMembersAsync(created, scope).ConfigureAwait(false);");
                builder.AppendLine("            }");
                builder.AppendLine("            catch (global::System.Exception cleanup) { cleanupFailure = cleanup; }");
                builder.AppendLine("            if (cleanupFailure is null)");
                builder.AppendLine("            {");
                builder.AppendLine("                throw;");
                builder.AppendLine("            }");
                builder.AppendLine();
                builder.AppendLine("            throw new global::System.AggregateException(failure, cleanupFailure);");
                builder.AppendLine("        }");
                builder.AppendLine("    }");
                builder.AppendLine();
            }
        }

        private static void EmitTree(StringBuilder builder, Models.CompositionInfo composition, string result)
        {
            builder.AppendLine("        try { return (" + result + ")await node0().ConfigureAwait(false); }");
            builder.AppendLine("        catch { scope.Dispose(); throw; }");
            foreach (var member in composition.Members.GroupBy(item => item.Feature).Select(group => group.First()))
            {
                var feature = member.Feature;
                builder.AppendLine("        async global::System.Threading.Tasks.ValueTask<" + FeatureInstanceTypeName + "> " + member.VariableName + "()");
                builder.AppendLine("        {");
                builder.AppendLine("            var endpoint = scope.CreateEndpoint(global::System.Guid.NewGuid(), " + (member.Parent is null ? "false" : "true") + ");");
                builder.AppendLine("            try");
                builder.AppendLine("            {");
                builder.AppendLine("                var (instance, services) = await " + feature.InstanceCoreMethodName + "(endpoint, " + feature.StateTypeName + ".Initial).ConfigureAwait(false);");
                builder.AppendLine("                try");
                builder.AppendLine("                {");
                if (member.Parent is null) builder.AppendLine("                    await instance.Own(scope).ConfigureAwait(false);");
                foreach (var route in composition.Routes.Where(route => route.Provider == member))
                    builder.AppendLine("                    scope.Register<" + route.RequestTypeName + ", " + route.ResponseTypeName + ">(instance.Id, (request, token) => services.Resolve<" + feature.Handler!.TypeName + ">()." + route.HandlerMethodName + "(request, token));");
                foreach (var subscription in composition.Subscriptions.Where(item => item.Subscriber == member))
                    builder.AppendLine("                    scope.Subscribe<" + subscription.NotificationTypeName + ">(instance.Id, notification => services.Resolve<" + feature.Handler!.TypeName + ">()." + subscription.AcceptorMethodName + "(notification));");
                var children = composition.Members.Where(item => item.Parent == member).ToArray();
                foreach (var child in children.Select(item => item.Feature).Distinct())
                {
                    var factory = composition.Members.First(item => item.Feature == child).VariableName;
                    builder.AppendLine("                    instance.RegisterChild<" + (child.ViewModel ?? child.Handler!).TypeName + ">(" + factory + ");");
                }
                foreach (var child in children)
                    builder.AppendLine("                    await instance.AddChildAsync<" + (child.Feature.ViewModel ?? child.Feature.Handler!).TypeName + ">().ConfigureAwait(false);");
                builder.AppendLine("                    return instance;");
                builder.AppendLine("                }");
                builder.AppendLine("                catch (global::System.Exception failure)");
                builder.AppendLine("                {");
                builder.AppendLine("                    try { await instance.DisposeAsync().ConfigureAwait(false); }");
                builder.AppendLine("                    catch (global::System.Exception cleanup) { throw new global::System.AggregateException(failure, cleanup); }");
                builder.AppendLine("                    throw;");
                builder.AppendLine("                }");
                builder.AppendLine("            }");
                builder.AppendLine("            catch { endpoint.Dispose(); throw; }");
                builder.AppendLine("        }");
            }
            builder.AppendLine("    }");
        }

        /// <summary>
        /// 发射组合句柄源码（声明类命名空间内的 partial 合并部分）。
        /// </summary>
        /// <param name="compositions">组合装配模型集合。</param>
        /// <returns>生成的 C# 源码；无组合时为 null。</returns>
        public static string? GenerateCompositionHandlesSource(IReadOnlyList<Models.CompositionInfo> compositions)
        {
            compositions = compositions.Where(item => item.Members[0].Feature.Declaration is null).ToArray();
            if (compositions.Count == 0)
            {
                return null;
            }

            StringBuilder builder = new();
            builder.AppendLine("// <auto-generated />");
            builder.AppendLine("#nullable enable");
            builder.AppendLine();

            foreach (IGrouping<string, Models.CompositionInfo> group in compositions.GroupBy(composition => composition.Namespace))
            {
                bool hasNamespace = group.Key.Length > 0;
                if (hasNamespace)
                {
                    builder.Append("namespace ").Append(group.Key).AppendLine();
                    builder.AppendLine("{");
                }

                foreach (Models.CompositionInfo composition in group)
                {
                    EmitCompositionHandle(builder, composition);
                }

                if (hasNamespace)
                {
                    builder.AppendLine("}");
                }
            }

            return builder.ToString();
        }

        private static void EmitCompositionHandle(StringBuilder builder, Models.CompositionInfo composition)
        {
            builder.AppendLine("/// <summary>");
            builder.AppendLine("/// 表示 " + composition.Name + " 组合的生成句柄：持有组合范围与各成员实例。");
            builder.AppendLine("/// </summary>");
            builder.AppendLine("public sealed partial class " + composition.Name + " : global::System.IAsyncDisposable");
            builder.AppendLine("{");
            builder.AppendLine("    private readonly " + CompositionScopeTypeName + " _scope;");
            builder.AppendLine();
            builder.AppendLine("    /// <summary>");
            builder.AppendLine("    /// 初始化组合句柄，由生成的组合构建器调用。");
            builder.AppendLine("    /// </summary>");
            builder.AppendLine("    /// <param name=\"scope\">组合范围。</param>");
            foreach (Models.CompositionMemberInfo member in composition.Members)
            {
                builder.AppendLine("    /// <param name=\"" + member.VariableName + "\">" + member.Feature.FeatureName + " 成员实例。</param>");
            }

            builder.AppendLine("    internal " + composition.Name + "(");
            builder.AppendLine("        " + CompositionScopeTypeName + " scope,");
            for (int index = 0; index < composition.Members.Count; index++)
            {
                Models.CompositionMemberInfo member = composition.Members[index];
                string suffix = index == composition.Members.Count - 1 ? ")" : ",";
                builder.AppendLine("        " + FeatureInstanceTypeName + "<" + member.Feature.ViewModel!.TypeName + "> "
                    + member.VariableName + suffix);
            }

            builder.AppendLine("    {");
            builder.AppendLine("        _scope = scope;");
            foreach (Models.CompositionMemberInfo member in composition.Members)
            {
                builder.AppendLine("        " + member.PropertyName + " = " + member.VariableName + ";");
            }

            builder.AppendLine("    }");
            builder.AppendLine();

            foreach (Models.CompositionMemberInfo member in composition.Members)
            {
                builder.AppendLine("    /// <summary>");
                builder.AppendLine("    /// 获取 " + member.PropertyName + " 成员实例。");
                builder.AppendLine("    /// </summary>");
                builder.AppendLine("    public " + FeatureInstanceTypeName + "<" + member.Feature.ViewModel!.TypeName + "> "
                    + member.PropertyName + " { get; }");
                builder.AppendLine();
            }

            builder.AppendLine("    /// <summary>");
            builder.AppendLine("    /// 逆序释放全部成员实例并关闭组合范围；任一成员或范围释放异常均不中断其余释放。");
            builder.AppendLine("    /// </summary>");
            builder.AppendLine("    /// <returns>释放任务。</returns>");
            builder.AppendLine("    public async global::System.Threading.Tasks.ValueTask DisposeAsync()");
            builder.AppendLine("    {");
            builder.Append("        await DisposeMembersAsync(new ");
            builder.Append(FeatureInstanceTypeName);
            builder.AppendLine("[]");
            builder.AppendLine("        {");
            foreach (Models.CompositionMemberInfo member in composition.Members)
            {
                builder.AppendLine("            " + member.PropertyName + ",");
            }

            builder.AppendLine("        }, _scope).ConfigureAwait(false);");
            builder.AppendLine("        global::System.GC.SuppressFinalize(this);");
            builder.AppendLine("    }");
            builder.AppendLine();
            builder.AppendLine("    /// <summary>");
            builder.AppendLine("    /// 逆序释放全部成员实例并关闭组合范围：任一成员或范围释放异常均不中断其余释放，结束后聚合所有清理异常。");
            builder.AppendLine("    /// 供正常关闭与构建回滚共用，确保两者清理语义一致。");
            builder.AppendLine("    /// </summary>");
            builder.AppendLine("    /// <param name=\"members\">按创建顺序排列的成员实例。</param>");
            builder.AppendLine("    /// <param name=\"scope\">组合范围。</param>");
            builder.AppendLine("    /// <returns>释放任务；任一清理异常时抛出聚合异常。</returns>");
            builder.AppendLine("    internal static async global::System.Threading.Tasks.ValueTask DisposeMembersAsync(");
            builder.AppendLine("        global::System.Collections.Generic.IReadOnlyList<" + FeatureInstanceTypeName + "> members,");
            builder.AppendLine("        " + CompositionScopeTypeName + " scope)");
            builder.AppendLine("    {");
            builder.AppendLine("        global::System.Collections.Generic.List<global::System.Exception>? failures = null;");
            builder.AppendLine("        for (int index = members.Count - 1; index >= 0; index--)");
            builder.AppendLine("        {");
            builder.AppendLine("            try { await members[index].DisposeAsync().ConfigureAwait(false); }");
            builder.AppendLine("            catch (global::System.Exception cleanup) { (failures ??= new()).Add(cleanup); }");
            builder.AppendLine("        }");
            builder.AppendLine();
            builder.AppendLine("        try { scope.Dispose(); }");
            builder.AppendLine("        catch (global::System.Exception cleanup) { (failures ??= new()).Add(cleanup); }");
            builder.AppendLine("        if (failures is not null) throw new global::System.AggregateException(failures);");
            builder.AppendLine("    }");
            builder.AppendLine("}");
            builder.AppendLine();
        }
    }
}
