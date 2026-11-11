using System.Linq;
using Microsoft.CodeAnalysis;
using MiKiNuo.Mvi.Generators.SourceGeneration;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>
/// 表示组合装配诊断的负例回归：驱动真实 <c>MviDiContainerGenerator</c>，
/// 验证 MVI0022-0027 在非法组合下显式报告，而非静默跳过。
/// </summary>
public sealed class MviCompositionDiagnosticTests
{
    /// <summary>同一请求契约存在两个提供方时报告 MVI0022。</summary>
    [Test]
    public async Task AmbiguousRouteProviders_Report_MVI0022_Async()
    {
        const string handler = """
            [MviFeature]
            public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle(typeof(DemoIntent.Go))]
                private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
                [MviRouteHandler(typeof(DemoRequest))]
                public ValueTask<DemoResponse> RouteOne(DemoRequest request, CancellationToken token) => ValueTask.FromResult(new DemoResponse());
                [MviRouteHandler(typeof(DemoRequest))]
                public ValueTask<DemoResponse> RouteTwo(DemoRequest request, CancellationToken token) => ValueTask.FromResult(new DemoResponse());
            }
            """;
        await AssertDiagnosticAsync(BuildSource(handler, Composition), "MVI0022");
    }

    /// <summary>消费方发送无提供方的请求时报告 MVI0023。</summary>
    [Test]
    public async Task MissingRouteProvider_Report_MVI0023_Async()
    {
        const string handler = """
            [MviFeature]
            public sealed partial class DemoHandler(IMviMediator mediator) : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle(typeof(DemoIntent.Go))]
                private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
                public ValueTask<DemoResponse> ConsumeAsync(CancellationToken token) => mediator.SendAsync(new OrphanRequest(), token);
            }
            """;
        const string extra = "public sealed record OrphanRequest : IMviRequest<DemoResponse>;";
        await AssertDiagnosticAsync(BuildSource(handler, Composition, extra), "MVI0023");
    }

    /// <summary>路由处理器签名非法时报告 MVI0024。</summary>
    [Test]
    public async Task InvalidRouteHandlerSignature_Report_MVI0024_Async()
    {
        const string handler = """
            [MviFeature]
            public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle(typeof(DemoIntent.Go))]
                private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
                [MviRouteHandler(typeof(DemoRequest))]
                public void BadRoute(DemoRequest request) { }
            }
            """;
        await AssertDiagnosticAsync(BuildSource(handler, Composition), "MVI0024");
    }

    /// <summary>组合声明类未标记 partial 时报告 MVI0025。</summary>
    [Test]
    public async Task NonPartialComposition_Report_MVI0025_Async()
    {
        const string composition = """
            [MviComposition(typeof(DemoHandler))]
            public sealed class NotPartialComposition { }
            """;
        await AssertDiagnosticAsync(BuildSource(BaseHandler, composition), "MVI0025");
    }

    /// <summary>组合成员不是已发现 Feature 时报告 MVI0026。</summary>
    [Test]
    public async Task UnknownCompositionMember_Report_MVI0026_Async()
    {
        const string composition = """
            [MviComposition(typeof(DemoHandler), typeof(string))]
            public sealed partial class UnknownMemberComposition { }
            """;
        await AssertDiagnosticAsync(BuildSource(BaseHandler, composition), "MVI0026");
    }

    /// <summary>嵌套处理器类型无法解析为符号时报告 MVI0027，而非静默跳过接线。</summary>
    [Test]
    public async Task NestedHandlerType_Report_MVI0027_Async()
    {
        const string handler = """
            public sealed partial class Outer
            {
                [MviFeature]
                public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
                {
                    [MviHandle(typeof(DemoIntent.Go))]
                    private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
                }
            }
            """;
        const string composition = """
            [MviComposition(typeof(Outer.DemoHandler))]
            public sealed partial class NestedComposition { }
            """;
        await AssertDiagnosticAsync(BuildSource(handler, composition), "MVI0027");
    }

    /// <summary>嵌套命名空间组合按符号命名空间发射句柄，不再用字符串减法推导。</summary>
    [Test]
    public async Task NestedNamespaceComposition_Emits_SymbolNamespace_Async()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using MiKiNuo.Mvi.Abstractions.DI;
            using MiKiNuo.Mvi.Abstractions.MVI.Intent;
            using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
            using MiKiNuo.Mvi.Abstractions.MVI.State;
            using MiKiNuo.Mvi.Binding.ViewModel;
            using MiKiNuo.Mvi.Runtime.MVI.Intent;
            using MiKiNuo.Mvi.Runtime.MVI.Reducer;

            namespace TestApp
            {
                public sealed record DemoState : IMviState { public static DemoState Initial { get; } = new(); }
                public abstract record DemoIntent : IMviIntent { public sealed record Go : DemoIntent; }
                public abstract record DemoMutation : IMviMutation<DemoState> { public sealed record Step : DemoMutation; }
                public sealed partial class DemoReducer : MviReducerBase<DemoState>
                {
                    [MviReduce(typeof(DemoMutation.Step))]
                    private static DemoState Apply(DemoState state, DemoMutation.Step change) => state;
                }
                public sealed partial class DemoViewModel : MviViewModelBase<DemoState, DemoIntent> { }
                [MviFeature]
                public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
                {
                    [MviHandle(typeof(DemoIntent.Go))]
                    private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
                }
            }

            namespace TestApp.Sub
            {
                [MviComposition(typeof(TestApp.DemoHandler))]
                public sealed partial class SubComposition { }
            }
            """;
        GeneratorDriverRunResult result = GeneratorTestHost.RunGenerator<MviDiContainerGenerator>(
            source, GeneratorTestHost.FrameworkReferences);
        string handles = result.GeneratedTrees
            .Single(tree => tree.FilePath.EndsWith("GeneratedMviCompositions.g.cs"))
            .GetText().ToString();

        await Assert.That(handles).Contains("namespace TestApp.Sub");
    }

    private const string BaseHandler = """
        [MviFeature]
        public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
        {
            [MviHandle(typeof(DemoIntent.Go))]
            private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        }
        """;

    private const string Composition = """
        [MviComposition(typeof(DemoHandler))]
        public sealed partial class DemoComposition { }
        """;

    private static async Task AssertDiagnosticAsync(string source, string id)
    {
        GeneratorDriverRunResult result = GeneratorTestHost.RunGenerator<MviDiContainerGenerator>(
            source, GeneratorTestHost.FrameworkReferences);
        await Assert.That(string.Join(",", result.Diagnostics.Select(diagnostic => diagnostic.Id))).Contains(id);
    }

    private static string BuildSource(string handler, string composition, string extra = "") => $$"""
        using System.Threading;
        using System.Threading.Tasks;
        using MiKiNuo.Mvi.Abstractions.DI;
        using MiKiNuo.Mvi.Abstractions.MVI.Intent;
        using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
        using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
        using MiKiNuo.Mvi.Abstractions.MVI.State;
        using MiKiNuo.Mvi.Binding.ViewModel;
        using MiKiNuo.Mvi.Runtime.MVI.Intent;
        using MiKiNuo.Mvi.Runtime.MVI.Mediator;
        using MiKiNuo.Mvi.Runtime.MVI.Reducer;

        namespace TestApp
        {
            public sealed record DemoState : IMviState { public static DemoState Initial { get; } = new(); }
            public abstract record DemoIntent : IMviIntent { public sealed record Go : DemoIntent; }
            public abstract record DemoMutation : IMviMutation<DemoState> { public sealed record Step : DemoMutation; }
            public sealed record DemoResponse;
            public sealed record DemoRequest : IMviRequest<DemoResponse>;
            public sealed partial class DemoReducer : MviReducerBase<DemoState>
            {
                [MviReduce(typeof(DemoMutation.Step))]
                private static DemoState Apply(DemoState state, DemoMutation.Step change) => state;
            }
            public sealed partial class DemoViewModel : MviViewModelBase<DemoState, DemoIntent> { }
            {{extra}}
            {{handler}}
            {{composition}}
        }
        """;
}