using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>
/// 表示 Handler 与 Reducer 标记方法声明的成对验证：
/// 合法消费者真实生成并运行，非法消费者在声明位置得到 MVI0201。
/// </summary>
public sealed class MviMethodDispatchTests
{
    /// <summary>合法签名组合必须生成可编译的分发入口。</summary>
    [Test]
    [Arguments(LegalHandler, LegalReducer)]
    [Arguments(IntentOnlyHandler, LegalReducer)]
    [Arguments(IntentAndContextHandler, LegalReducer)]
    [Arguments(IntentAndTokenHandler, LegalReducer)]
    [Arguments(VoidHandler, LegalReducer)]
    [Arguments(TaskHandler, LegalReducer)]
    [Arguments(LegalHandler + UnmarkedHelper, LegalReducer)]
    [Arguments(BaseAndDerivedHandler, LegalReducer)]
    [Arguments(LegalHandler, MutationOnlyReducer)]
    public async Task LegalSignaturesCompileAsync(string handler, string reducer)
    {
        var (_, errors) = GeneratorTestHost.CompileFramework(Build(handler, reducer));

        await Assert.That(string.Join("\n", errors)).IsEqualTo("");
    }

    /// <summary>非法签名必须在声明位置报告 MVI0201。</summary>
    [Test]
    [Arguments(MissingMessageHandler, LegalReducer, "private static ValueTask GoAsync")]
    [Arguments("[MviHandle] private static void Go(object intent) { }", LegalReducer, "Go(object intent)")]
    [Arguments("public override ValueTask HandleAsync(DemoIntent intent, IIntentContext<DemoState> context, CancellationToken cancellationToken) => default;\n[MiKiNuo.Mvi.Abstractions.MVI.Mediator.MviRouteHandler] private static void Route(DemoIntent.Go intent) {}", LegalReducer, "void Route")]
    [Arguments(TwoMessagesHandler, LegalReducer, "DemoIntent.Stop other")]
    [Arguments(UnknownParameterHandler, LegalReducer, "string extra")]
    [Arguments(ForeignContextHandler, LegalReducer, "IIntentContext<OtherState> context")]
    [Arguments(DuplicateHandler, LegalReducer, "GoAgain")]
    [Arguments("[MviHandle(Group = \"Account\")] void Login(DemoIntent.Go intent) {}\n[MviHandle(Group = \"Account\", Concurrency = MviConcurrency.Drop)] void Register(DemoIntent.Stop intent) {}", LegalReducer, "void Register")]
    [Arguments(AsyncVoidHandler, LegalReducer, "async void")]
    [Arguments(GenericResultHandler, LegalReducer, "Task<int>")]
    [Arguments(GenericMethodHandler, LegalReducer, "GoAsync<T>")]
    [Arguments(ByRefParameterHandler, LegalReducer, "ref int counter")]
    [Arguments(AbstractMessageHandler, LegalReducer, "DemoIntent intent")]
    [Arguments(TwoTokensHandler, LegalReducer, "CancellationToken second")]
    [Arguments(UnmarkedHandler, LegalReducer, "public sealed partial class DemoHandler")]
    [Arguments(LegalHandler, InstanceReducer, "private DemoState Step")]
    [Arguments(LegalHandler, WrongResultReducer, "DemoMutation Step")]
    [Arguments(LegalHandler, MissingMutationReducer, "Step(DemoState state)")]
    [Arguments(LegalHandler, TwoMutationsReducer, "DemoMutation.Reset second")]
    [Arguments(LegalHandler, TwoStatesReducer, "DemoState second")]
    [Arguments(LegalHandler, DuplicateReducer, "StepAgain")]
    [Arguments(LegalHandler, InterfaceMutationReducer, "IMviMutation<DemoState> mutation")]
    public async Task IllegalSignaturesReportAtDeclarationAsync(string handler, string reducer, string marker)
    {
        string source = Build(handler, reducer);
        var (_, errors) = GeneratorTestHost.CompileFramework(source);

        await Assert.That(errors.Any(error => error.Id == "MVI0201" && Line(error) == LineOf(source, marker))).IsTrue();
    }

    /// <summary>
    /// 真实生成的分发按参数类型路由：并发调用各自持有上下文，旧状态不被修改，
    /// 省略令牌时仍在执行前检查取消，异步失败和取消传回调用方。
    /// </summary>
    [Test]
    public async Task GeneratedDispatchIsolatesConcurrentCallsAsync()
    {
        await Assert.That(await GeneratorTestHost.ProbeFrameworkAsync(RuntimeSource)).IsTrue();
    }

    private static string Build(string handler, string reducer)
        => DiagnosticSource.Replace("//HANDLER", handler).Replace("//REDUCER", reducer);

    private static int Line(Diagnostic diagnostic) => diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1;

    private static int LineOf(string source, string marker)
    {
        string[] lines = source.Replace("\r\n", "\n").Split('\n');
        int index = Array.FindIndex(lines, line => line.Contains(marker, StringComparison.Ordinal));
        if (index < 0) throw new InvalidOperationException("找不到标记行：" + marker);
        return index + 1;
    }

    private const string LegalReducer = """
        [MviReduce]
        private static DemoState Step(DemoState state, DemoMutation.Step change) => state with { Count = state.Count + 1 };
        """;

    private const string MutationOnlyReducer = """
        [MviReduce]
        private static DemoState Step(DemoMutation.Step change) => DemoState.Initial;
        """;

    private const string InstanceReducer = """
        [MviReduce]
        private DemoState Step(DemoState state, DemoMutation.Step change) => state with { Count = state.Count + 1 };
        """;

    private const string WrongResultReducer = """
        [MviReduce]
        private static DemoMutation Step(DemoState state, DemoMutation.Step change) => change;
        """;

    private const string MissingMutationReducer = """
        [MviReduce]
        private static DemoState Step(DemoState state) => state;
        """;

    private const string TwoMutationsReducer = """
        [MviReduce]
        private static DemoState Step(DemoState state, DemoMutation.Step first, DemoMutation.Reset second) => state;
        """;

    private const string TwoStatesReducer = """
        [MviReduce]
        private static DemoState Step(DemoState first, DemoState second, DemoMutation.Step change) => first;
        """;

    private const string DuplicateReducer = """
        [MviReduce]
        private static DemoState Step(DemoState state, DemoMutation.Step change) => state;
        [MviReduce]
        private static DemoState StepAgain(DemoMutation.Step change) => DemoState.Initial;
        """;

    private const string InterfaceMutationReducer = """
        [MviReduce]
        private static DemoState Step(DemoState state, IMviMutation<DemoState> mutation) => state;
        """;

    private const string LegalHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken token) => ValueTask.CompletedTask;
        """;

    private const string IntentOnlyHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent) => ValueTask.CompletedTask;
        """;

    private const string IntentAndContextHandler = """
        [MviHandle]
        private static void GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context) => context.Reduce(new DemoMutation.Step());
        """;

    private const string IntentAndTokenHandler = """
        [MviHandle]
        private static Task GoAsync(DemoIntent.Go intent, CancellationToken token) => Task.CompletedTask;
        """;

    private const string VoidHandler = """
        [MviHandle]
        private static void GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context) => context.Reduce(new DemoMutation.Step());
        """;

    private const string TaskHandler = """
        [MviHandle]
        private static async Task GoAsync(DemoIntent.Go intent) { await Task.Yield(); }
        """;

    private const string UnmarkedHelper = """
        private static void Helper(DemoIntent.Stop intent) { }
        """;

    private const string BaseAndDerivedHandler = """
        [MviHandle]
        private static void HandleBase(DemoIntentBase intent) { }
        [MviHandle]
        private static void HandleDerived(DemoIntentDerived intent) { }
        """;

    private const string MissingMessageHandler = """
        [MviHandle]
        private static ValueTask GoAsync(IIntentContext<DemoState> context, CancellationToken token) => ValueTask.CompletedTask;
        """;

    private const string TwoMessagesHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent, DemoIntent.Stop other) => ValueTask.CompletedTask;
        """;

    private const string UnknownParameterHandler = """
        [MviHandle]
        private static ValueTask GoAsync(
            DemoIntent.Go intent,
            string extra)
            => ValueTask.CompletedTask;
        """;

    private const string ForeignContextHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent, IIntentContext<OtherState> context) => ValueTask.CompletedTask;
        """;

    private const string DuplicateHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent) => ValueTask.CompletedTask;
        [MviHandle]
        private static void GoAgain(DemoIntent.Go intent) { }
        """;

    private const string AsyncVoidHandler = """
        [MviHandle]
        private static async void GoAsync(DemoIntent.Go intent) { await Task.Yield(); }
        """;

    private const string GenericResultHandler = """
        [MviHandle]
        private static Task<int> GoAsync(DemoIntent.Go intent) => Task.FromResult(1);
        """;

    private const string GenericMethodHandler = """
        [MviHandle]
        private static ValueTask GoAsync<T>(DemoIntent.Go intent) => ValueTask.CompletedTask;
        """;

    private const string ByRefParameterHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent, ref int counter) => ValueTask.CompletedTask;
        """;

    private const string UnmarkedHandler = """
        private static ValueTask GoAsync(DemoIntent.Go intent) => ValueTask.CompletedTask;
        """;

    private const string AbstractMessageHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent intent) => ValueTask.CompletedTask;
        """;

    private const string TwoTokensHandler = """
        [MviHandle]
        private static ValueTask GoAsync(DemoIntent.Go intent, CancellationToken first, CancellationToken second) => ValueTask.CompletedTask;
        """;

    private const string DiagnosticSource = """
        using System;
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
        namespace DiagnosticProbe
        {
            public record DemoState(int Count = 0) : IMviState { public static DemoState Initial { get; } = new(); }
            public sealed record OtherState : IMviState { public static OtherState Initial { get; } = new(); }
            public abstract record DemoIntent : IMviIntent { public sealed record Go : DemoIntent; public sealed record Stop : DemoIntent; }
            public record DemoIntentBase : DemoIntent;
            public sealed record DemoIntentDerived : DemoIntentBase;
            public abstract record DemoMutation : IMviMutation<DemoState> { public sealed record Step : DemoMutation; public sealed record Reset : DemoMutation; }
            public sealed partial class DemoReducer : MviReducerBase<DemoState>
            {
                //REDUCER
            }
            public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
            {
                //HANDLER
            }
            [MviComponent]
            public sealed partial class DemoViewModel : MviViewModelBase<DemoState, DemoIntent> { }
        }
        """;

    private const string RuntimeSource = """
        using System;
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
        using DispatchProbe;
        namespace DispatchProbe
        {
            public sealed record ProbeState(int Count = 0, string Last = "") : IMviState
            { public static ProbeState Initial { get; } = new(); }
            public abstract record ProbeIntent : IMviIntent
            {
                public sealed record Slow(string Tag) : ProbeIntent;
                public sealed record Fast(string Tag) : ProbeIntent;
                public sealed record FailTask : ProbeIntent;
                public sealed record FailValue : ProbeIntent;
                public sealed record Wait : ProbeIntent;
                public sealed record Clear : ProbeIntent;
                public sealed record Unhandled : ProbeIntent;
            }
            public record ProbeBase(string Tag) : ProbeIntent;
            public sealed record ProbeDerived(string Tag) : ProbeBase(Tag);
            public abstract record ProbeMutation : IMviMutation<ProbeState>
            {
                public sealed record Step(string Tag) : ProbeMutation;
                public sealed record Reset : ProbeMutation;
            }
            public sealed partial class ProbeReducer : MviReducerBase<ProbeState>
            {
                [MviReduce]
                private static ProbeState Step(ProbeState state, ProbeMutation.Step change) => state with { Count = state.Count + 1, Last = change.Tag };
                [MviReduce]
                private static ProbeState Reset(ProbeMutation.Reset _) => ProbeState.Initial;
            }
            public sealed partial class ProbeHandler : MviIntentHandler<ProbeState, ProbeIntent>
            {
                public static readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                public static readonly TaskCompletionSource<bool> Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                public static readonly TaskCompletionSource<bool> WaitEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                public static readonly TaskCompletionSource<bool> WaitGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

                // 方法名不参与分发；省略令牌时框架仍在执行前检查取消。
                [MviHandle]
                private async Task ResumeLater(ProbeIntent.Slow intent, IIntentContext<ProbeState> context)
                {
                    ProbeState before = context.State;
                    Entered.TrySetResult(true);
                    await Gate.Task;
                    context.Reduce(new ProbeMutation.Step(intent.Tag));
                    if (before.Count != 1 || before.Last != "fast") throw new InvalidOperationException("旧状态被修改。");
                }
                [MviHandle]
                private void CommitNow(ProbeIntent.Fast intent, IIntentContext<ProbeState> context) => context.Reduce(new ProbeMutation.Step(intent.Tag));
                [MviHandle]
                private async Task FailTaskAsync(ProbeIntent.FailTask intent) { await Task.Yield(); throw new InvalidOperationException("任务失败。"); }
                [MviHandle]
                private ValueTask FailValueAsync(ProbeIntent.FailValue intent) => ValueTask.FromException(new InvalidOperationException("值任务失败。"));
                [MviHandle]
                private async Task WaitAsync(ProbeIntent.Wait intent, CancellationToken token)
                {
                    WaitEntered.TrySetResult(true);
                    await WaitGate.Task;
                    token.ThrowIfCancellationRequested();
                }
                [MviHandle]
                private void Clear(ProbeIntent.Clear intent, IIntentContext<ProbeState> context) => context.Reduce(new ProbeMutation.Reset());
                // 基类与派生类同时注册时，派生输入必须命中派生分支。
                [MviHandle]
                private void CommitBase(ProbeBase intent, IIntentContext<ProbeState> context) => context.Reduce(new ProbeMutation.Step("base:" + intent.Tag));
                [MviHandle]
                private void CommitDerived(ProbeDerived intent, IIntentContext<ProbeState> context) => context.Reduce(new ProbeMutation.Step("derived:" + intent.Tag));
                // 未标记方法不参与分发。
                private void NeverRegistered(ProbeIntent.Unhandled intent, IIntentContext<ProbeState> context) => context.Reduce(new ProbeMutation.Step("unhandled"));
            }
            [MviComponent]
            public sealed partial class ProbeViewModel : MviViewModelBase<ProbeState, ProbeIntent> { }
            public sealed class RecordingContext : IIntentContext<ProbeState>
            {
                public int Reductions;
                public ProbeState State => ProbeState.Initial;
                public void Reduce(IMviMutation<ProbeState> mutation) => Reductions++;
                public bool TryReduce(Func<ProbeState, bool> guard, IMviMutation<ProbeState> mutation) { Reductions++; return true; }
            }
        }
        public static class InstanceProbe
        {
            public static async Task<bool> Run()
                {
                    var container = new MviGeneratorTestAssembly.Composition.GeneratedMviContainer();
                    await using var composition = await container.CreateProbeComponentAsync();
                    var model = composition.ViewModel;
                    var dispatcher = model.GetIntentDispatcher();

                    await dispatcher.DispatchAsync(new ProbeIntent.Fast("fast"));
                    if (model.State.Count != 1 || model.State.Last != "fast") throw new InvalidOperationException("同步 void 处理方法未提交。");

                    try { await dispatcher.DispatchAsync(new ProbeIntent.Unhandled()); throw new InvalidOperationException("未标记方法被注册。"); }
                    catch (ArgumentException expected) { if (!expected.Message.Contains("未注册")) throw; }

                    // 慢调用恢复时，快调用已经结束；它仍必须使用自己的上下文提交。
                    Task slow = dispatcher.DispatchAsync(new ProbeIntent.Slow("slow")).AsTask();
                    await ProbeHandler.Entered.Task;
                    await dispatcher.DispatchAsync(new ProbeIntent.Fast("fast"));
                    if (model.State.Count != 2) throw new InvalidOperationException("快调用未先提交。");
                    ProbeHandler.Gate.TrySetResult(true);
                    await slow;
                    if (model.State.Count != 3 || model.State.Last != "slow") throw new InvalidOperationException("慢调用未使用自己的上下文提交。");

                    await dispatcher.DispatchAsync(new ProbeIntent.Clear());
                    if (model.State.Count != 0 || model.State.Last != "") throw new InvalidOperationException("单参数 Reducer 未重置状态。");

                    await dispatcher.DispatchAsync(new ProbeDerived("x"));
                    if (model.State.Last != "derived:x") throw new InvalidOperationException("派生输入被基类分支遮蔽。");
                    await dispatcher.DispatchAsync(new ProbeBase("y"));
                    if (model.State.Last != "base:y") throw new InvalidOperationException("基类输入未命中基类分支。");

                    try { await dispatcher.DispatchAsync(new ProbeIntent.FailTask()); throw new InvalidOperationException("Task 失败未传回调用方。"); }
                    catch (InvalidOperationException expected) { if (expected.Message != "任务失败。") throw; }

                    try { await dispatcher.DispatchAsync(new ProbeIntent.FailValue()); throw new InvalidOperationException("ValueTask 失败未传回调用方。"); }
                    catch (InvalidOperationException expected) { if (expected.Message != "值任务失败。") throw; }

                    using var cancellation = new CancellationTokenSource();
                    Task waiting = dispatcher.DispatchAsync(new ProbeIntent.Wait(), cancellation.Token).AsTask();
                    await ProbeHandler.WaitEntered.Task;
                    cancellation.Cancel();
                    ProbeHandler.WaitGate.TrySetResult(true);
                    try { await waiting; throw new InvalidOperationException("取消未传回调用方。"); }
                    catch (OperationCanceledException) { }

                    var handler = new ProbeHandler();
                    var recording = new RecordingContext();
                    try { await handler.HandleAsync(new ProbeIntent.Fast("x"), recording, new CancellationToken(true)); throw new InvalidOperationException("省略令牌时未在执行前检查取消。"); }
                    catch (OperationCanceledException) { }
                    if (recording.Reductions != 0) throw new InvalidOperationException("取消后仍执行了处理方法。");

                    return true;
            }
        }
        """;
}
