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
                string result = "global::MiKiNuo.Mvi.Runtime.MVI.Composition.IMviComponent" +
                    (root.ViewModel is null ? "" : "<" + root.ViewModel.TypeName + ">");
                builder.AppendLine("    /// <summary>");
                builder.AppendLine("    /// 创建 " + composition.Name + " 组合：组合范围、成员实例与通信接线一次完成。");
                builder.AppendLine("    /// </summary>");
                builder.AppendLine("    /// <returns>接线完成的组合句柄。</returns>");
                builder.AppendLine("    public async global::System.Threading.Tasks.ValueTask<" + result + "> Create"
                    + root.FeatureName + "ComponentAsync()");
                builder.AppendLine("    {");
                builder.AppendLine("        " + CompositionScopeTypeName + " scope = new();");
                EmitTree(builder, composition, result);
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
                    builder.AppendLine("                    scope.Register<" + route.RequestTypeName + ", " + route.ResponseTypeName + ">(instance.Id, (request, token) => services.Resolve<" + feature.Handler!.TypeName + ">().DispatchRequestAsync(request, token));");
                foreach (var subscription in composition.Subscriptions.Where(item => item.Subscriber == member))
                    builder.AppendLine("                    scope.Subscribe<" + subscription.NotificationTypeName + ">(instance.Id, notification => services.Resolve<" + feature.Handler!.TypeName + ">().AcceptNotification(notification));");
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
    }
}
