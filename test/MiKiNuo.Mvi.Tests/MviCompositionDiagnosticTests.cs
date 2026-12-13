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
    /// <summary>登录只声明界面组件即可独立创建。</summary>
    [Test]
    public async Task LoginNeedsNoCompositionAsync()
    {
        string source = GeneratedFeatureTests.FeatureSource.Replace("[MviFeature]", "")
            .Replace("[MviComposition(typeof(TestHandler))]", "")
            .Replace("public sealed partial class TestViewModel", "[MviComponent] public sealed partial class LoginViewModel")
            .Replace("TestHandler", "LoginHandler")
            .Replace("[MviBind] public partial string Text", "[MviBind(nameof(TestState.Count))] public partial int Count { get; }\n[MviBind] public partial string Text") + """
            public static class InstanceProbe
            {
                public static async Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var first = await container.CreateLoginComponentAsync();
                    await using var second = await container.CreateLoginComponentAsync();
                    first.ViewModel.Text = "alice";
                    first.ViewModel.Password = "sample";
                    await first.ViewModel.SubmitCommand.ExecuteAsync(null);
                    if (first.ViewModel.Count != 1 || second.ViewModel.Count != 0) return false;
                    await first.DisposeAsync();
                    return first.IsClosed && !second.IsClosed && first.Id != second.Id && first.ViewModel != second.ViewModel;
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    /// <summary>界面命令只调用本树中的无界面摘要，父组件负责关闭整树。</summary>
    [Test]
    public async Task PrescriptionTreeOwnsNestedComponentsAsync()
    {
        const string handler = """
            public sealed partial class DemoHandler(IMviMediator mediator) : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle]
                private async Task Add(DemoIntent.Go intent)
                {
                    if (await mediator.SendAsync(new AddItem()) != 1) throw new System.InvalidOperationException();
                }
            }
            """;
        const string extra = """
            public sealed record AddItem : IMviRequest<int>;
            [MviComponent]
            public sealed partial class SummaryHandler : MviIntentHandler<DemoState, SummaryIntent>, System.IDisposable
            {
                public static int Closed;
                private int count;
                public void Dispose() => Closed++;
                [MviRouteHandler(typeof(AddItem))]
                public ValueTask<int> Add(AddItem item, CancellationToken token) => ValueTask.FromResult(++count);
                [MviHandle] private static void Go(SummaryIntent intent) { }
            }
            """;
        string source = BuildSource(handler, "", extra)
            .Replace("public sealed partial class DemoViewModel", "[MviComponent(typeof(SummaryHandler))] public sealed partial class DemoViewModel")
            .Replace("MviViewModelBase<DemoState, DemoIntent> { }", """
                MviViewModelBase<DemoState, DemoIntent>
                {
                    [MiKiNuo.Mvi.Abstractions.MVI.Binding.MviCommand(typeof(DemoIntent.Go))]
                    public partial MiKiNuo.Mvi.Binding.Command.IMviAsyncCommand AddCommand { get; }
                }
                """)
            + """
            namespace TestApp
            {
                public sealed record SummaryIntent : IMviIntent;
                public sealed record Open : IMviIntent;
                [MviComponent(typeof(DemoViewModel))]
                public sealed partial class PrescriptionViewModel : MviViewModelBase<DemoState, Open> { }
                public sealed partial class PrescriptionHandler : MviIntentHandler<DemoState, Open>
                {
                    [MviHandle] private static void Handle(Open intent) { }
                }
            }
            public static class InstanceProbe
            {
                public static async Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var first = await container.CreatePrescriptionComponentAsync();
                    await using var second = await container.CreatePrescriptionComponentAsync();
                    var child = (MiKiNuo.Mvi.Runtime.MVI.Composition.IMviComponent<TestApp.DemoViewModel>)first.Children[0];
                    var other = (MiKiNuo.Mvi.Runtime.MVI.Composition.IMviComponent<TestApp.DemoViewModel>)second.Children[0];
                    var summary = child.Children[0];
                    await child.ViewModel.AddCommand.ExecuteAsync(null);
                    await summary.DisposeAsync();
                    if (child.Children.Count != 0) return false;
                    var western = await child.AddChildAsync<TestApp.SummaryHandler>("西药");
                    var herbal = await child.AddChildAsync<TestApp.SummaryHandler>("中药");
                    var independent = await other.AddChildAsync<TestApp.SummaryHandler>("西药");
                    if (western.ComponentKey != "西药" || western.InstanceId == independent.InstanceId) return false;
                    try { await child.AddChildAsync<TestApp.SummaryHandler>("西药"); return false; }
                    catch (System.InvalidOperationException) { }
                    if (child.Children.Count != 2) return false;
                    try { await child.Mediator.SendAsync(new TestApp.AddItem()); return false; }
                    catch (System.InvalidOperationException) { }
                    if (await child.Mediator.SendToAsync(herbal.InstanceId, new TestApp.AddItem()) != 1) return false;
                    if (await child.Mediator.SendToAsync("西药", new TestApp.AddItem()) != 1) return false;
                    await western.DisposeAsync();
                    if (await child.Mediator.SendAsync(new TestApp.AddItem()) != 2) return false;
                    var replacement = await child.AddChildAsync<TestApp.SummaryHandler>("西药");
                    if (replacement.InstanceId == western.InstanceId || await child.Mediator.SendToAsync("西药", new TestApp.AddItem()) != 1) return false;
                    await independent.DisposeAsync();
                    await first.DisposeAsync();
                    await other.ViewModel.AddCommand.ExecuteAsync(null);
                    return child.IsClosed && herbal.IsClosed && replacement.IsClosed && !other.IsClosed && TestApp.SummaryHandler.Closed == 5;
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    /// <summary>组件不得递归包含自身或同时声明旧业务入口。</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task InvalidComponentOwnershipIsRejectedAsync(bool cycle)
    {
        string handler = cycle ? BaseHandler.Replace("[MviFeature]", "") : BaseHandler;
        string attribute = cycle ? "[MviComponent(typeof(DemoViewModel))]" : "[MviComponent]";
        string source = BuildSource(handler, "").Replace("public sealed partial class DemoViewModel",
            attribute + " public sealed partial class DemoViewModel");
        await AssertDiagnosticAsync(source, "MVI0202");
    }

    /// <summary>同一请求契约存在两个提供方时报告 MVI0022。</summary>
    [Test]
    public async Task AmbiguousRouteProviders_Report_MVI0022_Async()
    {
        const string handler = """
            [MviFeature]
            public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle]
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
                [MviHandle]
                private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
                public ValueTask<DemoResponse> ConsumeAsync(CancellationToken token) => mediator.SendAsync(new OrphanRequest(), token);
            }
            """;
        const string extra = "public sealed record OrphanRequest : IMviRequest<DemoResponse>;";
        await AssertDiagnosticAsync(BuildSource(handler, Composition, extra), "MVI0023");
    }

    /// <summary>同名普通方法不声明中介者路由。</summary>
    [Test]
    public async Task UnrelatedSendAsyncDoesNotDeclareAConsumerAsync()
    {
        string handler = AddHandlerMethod("""
            public ValueTask<DemoResponse> Go() => RequestHelper.SendAsync(new DemoRequest());
            """);
        const string helper = """
            public static class RequestHelper
            {
                public static ValueTask<DemoResponse> SendAsync(DemoRequest request) => ValueTask.FromResult(new DemoResponse());
            }
            """;
        var (_, errors) = GeneratorTestHost.CompileFramework(BuildSource(handler, Composition, helper));

        await Assert.That(string.Join("\n", errors)).IsEqualTo("");
    }

    /// <summary>中介者端点调用支持反序的命名实参。</summary>
    [Test]
    public async Task MediatorEndpointNamedRequestReportsMissingProviderAsync()
    {
        string handler = AddHandlerMethod("""
            public ValueTask<DemoResponse> Go(MviMediatorEndpoint endpoint, CancellationToken token)
                => endpoint.SendAsync(cancellationToken: token, request: new DemoRequest());
            """);
        await AssertDiagnosticAsync(BuildSource(handler, Composition), "MVI0023");
    }

    /// <summary>通过具体实现调用时，仅识别实际的中介者接口实现。</summary>
    [Test]
    [Arguments("mediator.SendAsync(new DemoRequest())", false)]
    [Arguments("mediator.SendAsync<DemoResponse>(new DemoRequest())", true)]
    public async Task ConcreteMediatorRecognizesOnlyInterfaceImplementationAsync(string call, bool requiresRoute)
    {
        string handler = AddHandlerMethod($"public ValueTask<DemoResponse> Go(CustomMediator mediator) => {call};");
        const string extra = """
            public sealed class CustomMediator : IMviMediator
            {
                public ValueTask<DemoResponse> SendAsync(DemoRequest request) => ValueTask.FromResult(new DemoResponse());
                public ValueTask<TResponse> SendAsync<TResponse>(IMviRequest<TResponse> request, CancellationToken token = default)
                    => throw new System.NotSupportedException();
                public ValueTask<MviNotificationReport> PublishAsync<TNotification>(TNotification notification, CancellationToken token = default)
                    where TNotification : IMviNotification => throw new System.NotSupportedException();
            }
            """;
        var (_, errors) = GeneratorTestHost.CompileFramework(BuildSource(handler, Composition, extra));

        await Assert.That(errors.Any(diagnostic => diagnostic.Id == "MVI0023")).IsEqualTo(requiresRoute);
        await Assert.That(string.Join("\n", errors.Where(diagnostic => diagnostic.Id != "MVI0023"))).IsEqualTo("");
    }

    /// <summary>通过声明补充不可从 Handler 方法体识别的辅助方法调用。</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DirectAndDeclaredConsumptionBindToProviderAsync(bool useHelper)
    {
        const string handler = """
            [MviFeature]
            [MviConsumesRequest(typeof(DemoRequest))]
            [MviConsumesRequest(typeof(DemoRequest))]
            public sealed partial class DemoHandler(IMviMediator mediator) : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle]
                private async ValueTask HandleAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken token)
                {
                    await RequestHelper.SendAsync(mediator, token);
                    context.Reduce(new DemoMutation.Step());
                }
            }
            """;
        const string extra = """
            public static class RequestHelper
            {
                public static ValueTask<DemoResponse> SendAsync(IMviMediator mediator, CancellationToken token)
                    => mediator.SendAsync(new DemoRequest(), token);
            }
            public sealed record ProviderState : IMviState { public static ProviderState Initial { get; } = new(); }
            public sealed record ProviderIntent : IMviIntent;
            public sealed record ProviderMutation : IMviMutation<ProviderState>;
            public sealed partial class ProviderReducer : MviReducerBase<ProviderState>
            {
                [MviReduce]
                private static ProviderState Step(ProviderState state, ProviderMutation mutation) => state;
            }
            public sealed partial class ProviderViewModel : MviViewModelBase<ProviderState, ProviderIntent> { }
            [MviFeature]
            public sealed partial class ProviderHandler : MviIntentHandler<ProviderState, ProviderIntent>
            {
                [MviHandle]
                private static ValueTask IgnoreAsync(ProviderIntent intent, IIntentContext<ProviderState> context, CancellationToken token)
                    => ValueTask.CompletedTask;
                [MviRouteHandler(typeof(DemoRequest))]
                public ValueTask<DemoResponse> RouteAsync(DemoRequest request, CancellationToken token) => ValueTask.FromResult(new DemoResponse());
            }
            """;
        string consumer = useHelper ? handler : handler
            .Replace("[MviConsumesRequest(typeof(DemoRequest))]", "")
            .Replace("RequestHelper.SendAsync(mediator, token)", "mediator.SendAsync(new DemoRequest(), token)");
        string source = BuildSource(consumer, Composition.Replace("typeof(DemoHandler)", "typeof(DemoHandler), typeof(ProviderHandler)"), extra)
            .Replace("record DemoState :", "record DemoState(int Count = 0) :")
            .Replace("Apply(DemoState state, DemoMutation.Step change) => state;", "Apply(DemoState state, DemoMutation.Step change) => state with { Count = state.Count + 1 };");
        source += """
            public static class InstanceProbe
            {
                public static async Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var composition = await container.CreateDemoCompositionAsync();
                    await composition.Demo.ViewModel.GetIntentDispatcher().DispatchAsync(new TestApp.DemoIntent.Go());
                    return composition.Demo.ViewModel.State.Count == 1;
                }
            }
            """;
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(source)).IsTrue();
    }

    /// <summary>显式声明必须使用具体请求契约类型。</summary>
    [Test]
    [Arguments("string")]
    [Arguments("IMviRequest<DemoResponse>")]
    [Arguments("GenericRequest<>")]
    public async Task InvalidConsumptionDeclarationReportsDiagnosticAsync(string type)
    {
        string handler = $"[MviConsumesRequest(typeof({type}))]\n" + BaseHandler;
        await AssertDiagnosticAsync(BuildSource(handler, Composition, GenericRequest), "MVI0028");
    }

    /// <summary>接口类型实参的实际请求类型须显式声明。</summary>
    [Test]
    [Arguments("IMviRequest<DemoResponse>")]
    [Arguments("GenericRequest<T>")]
    public async Task UnknownRequestTypeRequiresExplicitContractAsync(string requestType)
    {
        string handler = AddHandlerMethod($"""
            public ValueTask<DemoResponse> Go<T>(IMviMediator mediator, {requestType} request)
                => mediator.SendAsync(request);
            """);
        await AssertDiagnosticAsync(BuildSource(handler, Composition, GenericRequest), "MVI0030");
    }

    /// <summary>Feature 实例组件不能注入容器单例。</summary>
    [Test]
    public async Task SingletonCapturingFeatureDependencyReportsDiagnosticAsync()
    {
        const string extra = """
            [DiService] public sealed class Consumer(DemoHandler handler) { public DemoHandler Handler { get; } = handler; }
            """;
        await AssertDiagnosticAsync(BuildSource(BaseHandler, Composition, extra), "MVI0029");
    }

    /// <summary>路由处理器签名非法时报告 MVI0024。</summary>
    [Test]
    public async Task InvalidRouteHandlerSignature_Report_MVI0024_Async()
    {
        const string handler = """
            [MviFeature]
            public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
            {
                [MviHandle]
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
                    [MviHandle]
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
            using MiKiNuo.Mvi.Abstractions.MVI.Reducer;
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
                    [MviReduce]
                    private static DemoState Apply(DemoState state, DemoMutation.Step change) => state;
                }
                public sealed partial class DemoViewModel : MviViewModelBase<DemoState, DemoIntent> { }
                [MviFeature]
                public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
                {
                    [MviHandle]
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

    private const string GenericRequest = "public sealed record GenericRequest<T> : IMviRequest<DemoResponse>;";

    private const string BaseHandler = """
        [MviFeature]
        public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
        {
            [MviHandle]
            private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        }
        """;

    private const string Composition = """
        [MviComposition(typeof(DemoHandler))]
        public sealed partial class DemoComposition { }
        """;

    private static string AddHandlerMethod(string method) => BaseHandler.Insert(BaseHandler.LastIndexOf('}'), method);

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
        using MiKiNuo.Mvi.Abstractions.MVI.Reducer;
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
                [MviReduce]
                private static DemoState Apply(DemoState state, DemoMutation.Step change) => state;
            }
            public sealed partial class DemoViewModel : MviViewModelBase<DemoState, DemoIntent> { }
            {{extra}}
            {{handler}}
            {{composition}}
        }
        """;
}
