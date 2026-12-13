using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using MiKiNuo.Mvi.Generators.Analyzers;
using TUnit.Assertions;
using TUnit.Core;

namespace MiKiNuo.Mvi.Tests;

/// <summary>
/// 表示 Handler 与 ViewModel 职责边界的成对验证：
/// 合法写法不产生诊断，可静态确定的越界写法给出纠正方向，且一处违规只报告一次。
/// </summary>
public sealed class MviBoundaryAnalyzerTests
{
    /// <summary>局部等待、显式传递上下文和必要的同步资源不构成越界。</summary>
    [Test]
    public async Task HandlerLocalAwaitAndExplicitContextAreAllowedAsync()
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(Build(LegalHandlerMembers, ""));

        await Assert.That(string.Join("\n", diagnostics.Select(diagnostic => diagnostic.Id))).IsEqualTo("");
    }

    /// <summary>只读展示计算、私有纯辅助方法和普通方法名不构成越界。</summary>
    [Test]
    public async Task ViewModelPureDisplayComputationIsAllowedAsync()
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(Build(LegalHandlerMembers, LegalViewModelMembers));

        await Assert.That(string.Join("\n", diagnostics.Select(diagnostic => diagnostic.Id))).IsEqualTo("");
    }

    /// <summary>构造函数和释放钩子可以初始化或清理草稿缓冲。</summary>
    [Test]
    public async Task ViewModelLifecycleMayInitializeDraftsAsync()
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(Build(LegalHandlerMembers, LifecycleViewModelMembers));

        await Assert.That(string.Join("\n", diagnostics.Select(diagnostic => diagnostic.Id))).IsEqualTo("");
    }

    /// <summary>Handler 中可静态确定的越界写法必须给出纠正方向。</summary>
    [Test]
    [Arguments(AsyncVoidHelper, "MVI0031", 1)]
    [Arguments(LocalFunctionAsyncVoidHelper, "MVI0031", 1)]
    [Arguments(DiscardedTaskHelper, "MVI0032", 1)]
    [Arguments(DiscardAssignmentHelper, "MVI0032", 1)]
    [Arguments(ConfigureAwaitHelper, "MVI0032", 1)]
    [Arguments(SavedContextHelper, "MVI0033", 1)]
    [Arguments(CoalescedContextHelper, "MVI0033", 1)]
    [Arguments(SavedTaskHelper, "MVI0033", 1)]
    [Arguments(ForeignStoreHelper, "MVI0021", 1)]
    public async Task HandlerViolationsReportDirectionAsync(string members, string id, int count)
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(Build(LegalHandlerMembers + members, ""));

        await Assert.That(string.Join(",", diagnostics.Select(diagnostic => diagnostic.Id))).IsEqualTo(string.Join(",", Enumerable.Repeat(id, count)));
    }

    /// <summary>ViewModel 中可静态确定的越界写法必须给出纠正方向。</summary>
    [Test]
    [Arguments(MediatorCallMembers, "MVI0034", 1)]
    [Arguments(EndpointCallMembers, "MVI0034", 1)]
    [Arguments(ServiceCallMembers, "MVI0034", 1)]
    [Arguments(IoCallMembers, "MVI0034", 1)]
    [Arguments(StoreDispatchMembers, "MVI0034", 1)]
    [Arguments(DispatcherMembers, "MVI0034", 2)]
    [Arguments(OwnDispatchMembers, "MVI0034", 1)]
    [Arguments(DraftMutationMembers, "MVI0035", 1)]
    [Arguments(StateMutationMembers, "MVI0035", 1)]
    [Arguments(StateIndexerMembers, "MVI0035", 1)]
    [Arguments(StateArrayMembers, "MVI0035", 1)]
    [Arguments(StateFieldMembers, "MVI0035", 1)]
    [Arguments(SetPropertyMembers, "MVI0035", 1)]
    [Arguments(ForeignStoreMembers, "MVI0021", 1)]
    public async Task ViewModelViolationsReportDirectionAsync(string members, string id, int count)
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(Build(LegalHandlerMembers, members));

        await Assert.That(string.Join(",", diagnostics.Select(diagnostic => diagnostic.Id))).IsEqualTo(string.Join(",", Enumerable.Repeat(id, count)));
    }

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
        => GeneratorTestHost.AnalyzeFrameworkAsync(source, new MviHandlerBoundaryAnalyzer(), new MviViewModelBoundaryAnalyzer(), new MviCommunicationBoundaryAnalyzer());

    private static string Build(string handler, string viewModel)
        => BoundarySource.Replace("//HANDLER", handler).Replace("//VIEWMODEL", viewModel);

    private const string LegalHandlerMembers = """
        private readonly SemaphoreSlim _operations = new(1, 1);
        private static Task WorkAsync(CancellationToken token) => Task.CompletedTask;
        [MviHandle]
        private async Task GoAsync(DemoIntent.Go intent, IIntentContext<DemoState> context, CancellationToken token)
        {
            Task pending = WorkAsync(token);
            await pending;
            await CommitAsync(context, token);
            await _operations.WaitAsync(token);
            try { context.Reduce(new DemoMutation()); }
            finally { _operations.Release(); }
        }
        private static Task CommitAsync(IIntentContext<DemoState> context, CancellationToken token) => Task.CompletedTask;
        """;

    private const string AsyncVoidHelper = """
        private static async void FireAndForget() { await Task.Yield(); }
        """;

    private const string LocalFunctionAsyncVoidHelper = """
        private static void Run() { async void Fire() { await Task.Yield(); } Fire(); }
        """;

    private const string DiscardedTaskHelper = """
        private static void Discard() { WorkAsync(CancellationToken.None); }
        """;

    private const string DiscardAssignmentHelper = """
        private static void Discard() { _ = WorkAsync(CancellationToken.None); }
        """;

    private const string ConfigureAwaitHelper = """
        private static void Discard() { WorkAsync(CancellationToken.None).ConfigureAwait(false); }
        """;

    private const string SavedContextHelper = """
        private IIntentContext<DemoState>? _saved;
        private void Save(IIntentContext<DemoState> context) => _saved = context;
        """;

    private const string CoalescedContextHelper = """
        private IIntentContext<DemoState>? _saved;
        private void Save(IIntentContext<DemoState> context) => _saved ??= context;
        """;

    private const string SavedTaskHelper = """
        private Task? _pending;
        private void Save(Task task) => _pending = task;
        """;

    private const string ForeignStoreHelper = """
        private int Peek(IMviStore<OtherState, OtherIntent> store) => store.CurrentState.Value;
        """;

    private const string LegalViewModelMembers = """
        [MviBind] public partial string UserName { get; set; }
        [MviCommand(typeof(DemoIntent.Go), CanExecuteProperty = nameof(CanSubmit))]
        public partial IMviAsyncCommand SubmitCommand { get; }
        public bool CanSubmit => !State.IsBusy && HasText(UserName);
        private static bool HasText(string value) => !string.IsNullOrWhiteSpace(value);
        private string Display => UserName.ToUpperInvariant() + State.Items.Count;
        public int Submit() => State.Items.Contains(1) ? 1 : 0;
        public int Compute(HelperService helper) => helper.Compute();
        """;

    private const string LifecycleViewModelMembers = """
        [MviBind] public partial string UserName { get; set; }
        private bool _ready;
        private string _draft = "";
        public DemoViewModel(IMviStore<DemoState, DemoIntent> store) : base(store)
        {
            _ready = true;
            SetProperty(ref _draft, "init");
            InitializeBindings();
        }
        protected override void OnDispose() => _ready = false;
        """;

    private const string MediatorCallMembers = """
        public ValueTask<bool> Send(IMviMediator mediator) => mediator.SendAsync(new DemoRequest());
        """;

    private const string EndpointCallMembers = """
        public ValueTask<bool> Send(MviMediatorEndpoint endpoint) => endpoint.SendAsync(new DemoRequest());
        """;

    private const string ServiceCallMembers = """
        public void Run(IDemoService service) => service.Run();
        """;

    private const string IoCallMembers = """
        public string Read() => File.ReadAllText("probe.txt");
        """;

    private const string StoreDispatchMembers = """
        public ValueTask<MiKiNuo.Mvi.Abstractions.MVI.Intent.MviExecutionResult> Go() => Store.DispatchAsync(new DemoIntent.Go());
        """;

    private const string DispatcherMembers = """
        public ValueTask<MiKiNuo.Mvi.Abstractions.MVI.Intent.MviExecutionResult> Go() => GetIntentDispatcher().DispatchAsync(new DemoIntent.Go());
        """;

    private const string OwnDispatchMembers = """
        public ValueTask<MiKiNuo.Mvi.Abstractions.MVI.Intent.MviExecutionResult> Go() => DispatchAsync(new DemoIntent.Go());
        """;

    private const string DraftMutationMembers = """
        [MviBind] public partial string UserName { get; set; }
        public bool CanSubmit { get { UserName = "x"; return true; } }
        """;

    private const string StateMutationMembers = """
        public int Total { get { State.Items.Add(1); return State.Items.Count; } }
        """;

    private const string StateIndexerMembers = """
        public int Total { get { State.Items[0] = 1; return State.Items.Count; } }
        """;

    private const string StateArrayMembers = """
        public int Total { get { State.Values[0] = 1; return State.Values.Length; } }
        """;

    private const string StateFieldMembers = """
        public int Total { get { State.Nested.Count = 1; return State.Items.Count; } }
        """;

    private const string SetPropertyMembers = """
        private string _draft = "";
        public bool CanSubmit { get { SetProperty(ref _draft, "x"); return true; } }
        """;

    private const string ForeignStoreMembers = """
        public int Peek(IMviStore<OtherState, OtherIntent> store) => store.CurrentState.Value;
        """;

    private const string BoundarySource = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;
        using System.Threading.Tasks;
        using MiKiNuo.Mvi.Abstractions.DI;
        using MiKiNuo.Mvi.Abstractions.MVI.Binding;
        using MiKiNuo.Mvi.Abstractions.MVI.Intent;
        using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
        using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
        using MiKiNuo.Mvi.Abstractions.MVI.Reducer;
        using MiKiNuo.Mvi.Abstractions.MVI.State;
        using MiKiNuo.Mvi.Binding.Command;
        using MiKiNuo.Mvi.Binding.ViewModel;
        using MiKiNuo.Mvi.Runtime.MVI.Intent;
        using MiKiNuo.Mvi.Runtime.MVI.Mediator;
        using MiKiNuo.Mvi.Runtime.MVI.Reducer;
        using MiKiNuo.Mvi.Runtime.MVI.Store;
        namespace BoundaryProbe
        {
            public sealed class NestedBox { public int Count; }
            public sealed record DemoState : IMviState
            {
                public bool IsBusy { get; init; }
                public List<int> Items { get; init; } = new();
                public int[] Values { get; init; } = [];
                public NestedBox Nested { get; init; } = new();
                public static DemoState Initial { get; } = new();
            }
            public sealed record OtherState(int Value = 0) : IMviState { public static OtherState Initial { get; } = new(); }
            public sealed record OtherIntent : IMviIntent;
            public abstract record DemoIntent : IMviIntent { public sealed record Go : DemoIntent; }
            public sealed record DemoMutation : IMviMutation<DemoState>;
            public sealed record DemoRequest : IMviRequest<bool>;
            public interface IDemoService { void Run(); }
            [DiService(ServiceLifetime.Scoped, ServiceType = typeof(IDemoService))]
            public sealed class DemoService : IDemoService { public void Run() { } }
            public sealed class HelperService { public int Compute() => 0; }
            public sealed partial class DemoReducer : MviReducerBase<DemoState>
            {
                [MviReduce]
                private static DemoState Step(DemoState state, DemoMutation change) => state;
            }
            [MviFeature]
            public sealed partial class DemoHandler : MviIntentHandler<DemoState, DemoIntent>
            {
                //HANDLER
            }
            public sealed partial class DemoViewModel : MviViewModelBase<DemoState, DemoIntent>
            {
                //VIEWMODEL
            }
            [MviComposition(typeof(DemoHandler))]
            public sealed partial class DemoComposition { }
        }
        """;
}
