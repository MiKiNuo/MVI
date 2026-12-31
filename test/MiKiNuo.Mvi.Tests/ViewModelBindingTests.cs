using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using System.Collections.Concurrent;
using MiKiNuo.Mvi.Abstractions.MVI.Binding;
using MiKiNuo.Mvi.Binding.Command;
using MiKiNuo.Mvi.Binding.Disposables;
using MiKiNuo.Mvi.Binding.EventBinding;
using MiKiNuo.Mvi.Binding.Threading;
using MiKiNuo.Mvi.Binding.ViewModel;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using TUnit.Assertions;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>测试 UI 调度所有权与声明式输入。</summary>
public sealed class ViewModelBindingTests
{
    /// <summary>旧拒绝已排到 UI 队列时，新编辑仍有优先权。</summary>
    [Test] public async Task OlderRejectionCannotRestoreNewEditAsync()
    {
        await using var store = TestCheck.Store();
        var ui = new QueueUiDispatcher();
        var delayed = new DelayedStore(store);
        delayed.Result.SetResult(MviExecutionResult.Dropped);
        using var model = new ProjectionViewModel(delayed, ui);
        ui.Drain();
        int changes = 0;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.Label)) changes++; };
        model.Label = "first";
        model.Label = "first";
        model.Label = "second";
        model.Label = "first";
        ui.Drain();
        await Assert.That(string.Join(",", delayed.Values)).IsEqualTo("first,second,first");
        await Assert.That(changes).IsEqualTo(1);
        await Assert.That(model.Label).IsEqualTo(store.CurrentState.Label);
    }

    /// <summary>在途编辑可以改回原值，自定义存储拒绝时保留输入。</summary>
    [Test] public async Task PendingEditAndDelayedDropAsync()
    {
        await using var store = new MviStore<CounterState, CounterIntent>(new() { Label = "A" }, new CounterHandler(), new CounterReducer());
        var delayed = new DelayedStore(store);
        using var model = new ProjectionViewModel(delayed);
        model.Label = "B";
        model.Label = "A";
        model.Draft = "secret";
        var submit = model.Submit.ExecuteAsync(null);
        delayed.Result.SetResult(MviExecutionResult.Dropped);
        await submit;
        await Assert.That(string.Join(",", delayed.Values)).IsEqualTo("B,A,secret");
        await Assert.That(model.Draft).IsEqualTo("secret");
    }
    /// <summary>就绪检查不等待排队投影。</summary>
    [Test]
    public async Task ReadinessDoesNotWaitForQueuedProjectionAsync()
    {
        await using var store = TestCheck.Store();
        QueueUiDispatcher dispatcher = new();
        using CounterViewModel model = new(store, dispatcher);
        model.VerifyBindingsInitialized();
        await Assert.That(model.RenameCommand is not null).IsTrue();
    }

    /// <summary>初始化仅尝试一次，失败时清理命令。</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InitializationIsSingleAttemptAndFailureCleansUpAsync(bool fail)
    {
        await using var store = TestCheck.Store();
        using InitializationProbe model = new(store, fail);
        bool failed = false;
        try { model.Initialize(); } catch (InvalidOperationException) { failed = true; }
        await Assert.That(failed).IsEqualTo(fail);
        await Assert.That(model.Cleaned).IsEqualTo(fail);
        await Assert.That(model.Command!.CanExecute(null)).IsEqualTo(!fail);
        bool repeated = false;
        try { model.Initialize(); } catch (InvalidOperationException) { repeated = true; }
        await Assert.That(repeated).IsTrue();
        bool ready = true;
        try { model.VerifyBindingsInitialized(); } catch (InvalidOperationException) { ready = false; }
        await Assert.That(ready).IsEqualTo(!fail);
    }

    /// <summary>后台状态提交不能立即改写 UI 拥有的属性缓冲。</summary>
    [Test] public async Task EntireProjectionIsQueuedOnUiDispatcherAsync()
    {
        await using var store = TestCheck.Store(); QueueUiDispatcher dispatcher = new();
        using CounterViewModel model = new(store, dispatcher); dispatcher.Drain();
        await Task.Run(async () => await store.DispatchAsync(new CounterIntent.Increment()));
        await Assert.That(model.Count).IsEqualTo(0);
        await Assert.That(store.CurrentState.Count).IsEqualTo(1);
        dispatcher.Drain();
        await Assert.That(model.Count).IsEqualTo(1);
        await Assert.That(model.State.Count).IsEqualTo(1);
    }
    /// <summary>释放后已经排队的状态回调失效。</summary>
    [Test] public async Task QueuedProjectionCannotMutateDisposedModelAsync()
    {
        await using var store = TestCheck.Store(); QueueUiDispatcher dispatcher = new();
        CounterViewModel model = new(store, dispatcher); dispatcher.Drain();
        await store.DispatchAsync(new CounterIntent.Increment());
        model.Dispose(); dispatcher.Drain();
        await Assert.That(model.Count).IsEqualTo(0);
        await store.DispatchAsync(new CounterIntent.Increment());
        await Assert.That(store.CurrentState.Count).IsEqualTo(2);
    }
    /// <summary>一轮通知读取到的是同一完整状态投影。</summary>
    [Test] public async Task NotificationSeesCompleteProjectionAsync()
    {
        await using var store = TestCheck.Store();
        using CounterViewModel model = new(store);
        bool consistent = true;
        model.PropertyChanged += (_, _) => consistent &= model.Count == model.State.Count && model.Label == model.State.Label;
        await store.DispatchAsync(new CounterIntent.Increment());
        await store.DispatchAsync(new CounterIntent.Rename("x"));
        await Assert.That(consistent).IsTrue();
    }
    /// <summary>本地输入不会被业务状态更新覆盖。</summary>
    [Test] public async Task LocalDraftSurvivesUnrelatedStateProjectionAsync()
    {
        await using var store = TestCheck.Store(); using CounterViewModel model = new(store);
        model.Draft = "new input";
        await store.DispatchAsync(new CounterIntent.Rename("server state"));
        await Assert.That(model.Draft).IsEqualTo("new input");
        await model.RenameCommand.ExecuteAsync(null);
        await Assert.That(store.CurrentState.Label).IsEqualTo("new input");
    }
    /// <summary>业务拒绝且 Store 未发出新值时，可写投影恢复已提交值且不重复派发。</summary>
    [Test] public async Task RejectedProjectionRestoresCommittedValueWithoutRedispatchAsync()
    {
        RejectingHandler handler = new();
        await using var store = new MviStore<CounterState, CounterIntent>(CounterState.Initial with { Label = "committed" }, handler, new CounterReducer());
        QueueUiDispatcher dispatcher = new();
        using ProjectionViewModel model = new(store, dispatcher);
        dispatcher.Drain();
        model.Draft = "draft";
        model.Label = "rejected";
        dispatcher.Drain();
        await Assert.That(model.Label).IsEqualTo("committed");
        await Assert.That(model.Draft).IsEqualTo("draft");
        await Assert.That(model.Count).IsEqualTo(0);
        await Assert.That(handler.Dispatches).IsEqualTo(1);
    }
    /// <summary>业务接受时，可写投影显示已提交的新值。</summary>
    [Test] public async Task AcceptedProjectionShowsCommittedValueAsync()
    {
        await using var store = TestCheck.Store();
        QueueUiDispatcher dispatcher = new();
        using ProjectionViewModel model = new(store, dispatcher);
        dispatcher.Drain();
        model.Label = "accepted";
        dispatcher.Drain();
        await Assert.That(model.Label).IsEqualTo("accepted");
        await Assert.That(model.State.Label).IsEqualTo("accepted");
    }
    /// <summary>恢复通知期间控件回写不同值不会再次派发。</summary>
    [Test] public async Task RestoreNotificationDoesNotRedispatchOnControlEchoAsync()
    {
        RejectingHandler handler = new();
        await using var store = new MviStore<CounterState, CounterIntent>(CounterState.Initial with { Label = "committed" }, handler, new CounterReducer());
        QueueUiDispatcher dispatcher = new();
        using ProjectionViewModel model = new(store, dispatcher);
        dispatcher.Drain();
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProjectionViewModel.Label)) model.Label = "echo"; };
        model.Label = "rejected";
        dispatcher.Drain();
        await Assert.That(handler.Dispatches).IsEqualTo(1);
        await Assert.That(model.Label).IsEqualTo("committed");
    }
    /// <summary>只读状态投影不生成 setter，仍不可写。</summary>
    [Test] public async Task ReadOnlyProjectionHasNoSetterAsync()
    {
        await Assert.That(typeof(ProjectionViewModel).GetProperty(nameof(ProjectionViewModel.Count))!.SetMethod).IsNull();
    }
}
/// <summary>拒绝所有修改的处理器，模拟业务拒绝且 Store 不发布新值。</summary>
internal sealed class RejectingHandler : IIntentHandler<CounterIntent, CounterState>
{
    /// <summary>获取收到的意图数量。</summary>
    public int Dispatches { get; private set; }
    /// <inheritdoc/>
    public ValueTask HandleAsync(CounterIntent intent, IIntentContext<CounterState> context, CancellationToken cancellationToken)
    { Dispatches++; return ValueTask.CompletedTask; }
}
/// <summary>包含可写投影、只读投影与本地草稿的真实生成模型。</summary>
public sealed partial class ProjectionViewModel : MviViewModelBase<CounterState, CounterIntent>
{
    /// <summary>清理已接纳的草稿。</summary>
    [MviCommand(typeof(CounterIntent.Rename), nameof(Draft), ClearAfterCapture = [nameof(Draft)])]
    public partial IMviAsyncCommand Submit { get; }
    /// <summary>获取或设置可写状态投影，只能通过 Intent 请求修改。</summary>
    [MviBind(nameof(CounterState.Label), IntentType = typeof(CounterIntent.Rename))]
    public partial string Label { get; set; }
    /// <summary>获取只读状态投影。</summary>
    [MviBind] public partial int Count { get; }
    /// <summary>获取或设置本地输入草稿。</summary>
    [MviBind] public partial string Draft { get; set; }
}
/// <summary>验证生成绑定初始化与失败清理。</summary>
/// <param name="store">借用的状态存储。</param>
/// <param name="fail">是否拒绝初次投影。</param>
internal sealed partial class InitializationProbe(IMviStore<CounterState, CounterIntent> store, bool fail)
    : MviViewModelBase<CounterState, CounterIntent>(fail ? new InitializationStore(store) : store)
{
    internal bool Cleaned;
    internal void Initialize() => InitializeBindings();
    /// <summary>获取生成的测试命令。</summary>
    [MviCommand(typeof(CounterIntent.Increment))]
    public partial IMviAsyncCommand Command { get; }
    /// <inheritdoc/>
    protected override void OnDispose() => Cleaned = true;
}
/// <summary>延迟返回准入结果。</summary>
/// <param name="store">借用的状态源。</param>
internal sealed class DelayedStore(IMviStore<CounterState, CounterIntent> store) : IMviStore<CounterState, CounterIntent>
{
    internal TaskCompletionSource<MviExecutionResult> Result { get; } = new();
    internal List<string> Values { get; } = [];
    /// <inheritdoc/>
    public CounterState CurrentState => store.CurrentState;
    /// <inheritdoc/>
    public R3.Observable<CounterState> States => store.States;
    /// <inheritdoc/>
    public ValueTask<MviExecutionResult> DispatchAsync(CounterIntent intent, CancellationToken cancellationToken = default)
    {
        Values.Add(((CounterIntent.Rename)intent).Label);
        return new(Result.Task);
    }
    /// <inheritdoc/>
    public bool TryPost(CounterIntent intent) => false;
}
/// <summary>模拟初始化期间状态流不可用。</summary>
/// <param name="store">借用的状态存储。</param>
internal sealed class InitializationStore(IMviStore<CounterState, CounterIntent> store) : IMviStore<CounterState, CounterIntent>
{
    /// <inheritdoc/>
    public CounterState CurrentState => store.CurrentState;
    /// <inheritdoc/>
    public R3.Observable<CounterState> States => throw new InvalidOperationException("subscription unavailable");
    /// <inheritdoc/>
    public ValueTask<MviExecutionResult> DispatchAsync(CounterIntent intent, CancellationToken cancellationToken = default)
        => store.DispatchAsync(intent, cancellationToken);
    /// <inheritdoc/>
    public bool TryPost(CounterIntent intent) => store.TryPost(intent);
}
/// <summary>真实生成的属性与命令，不使用模拟基类。</summary>
public sealed partial class CounterViewModel : MviViewModelBase<CounterState, CounterIntent>
{
    /// <summary>获取状态计数。</summary>
    [MviBind] public partial int Count { get; }
    /// <summary>获取状态名称。</summary>
    [MviBind] public partial string Label { get; }
    /// <summary>获取或设置未提交输入。</summary>
    [MviBind] public partial string Draft { get; set; }
    /// <summary>提交本地输入的快照。</summary>
    [MviCommand(typeof(CounterIntent.Rename), nameof(Draft))]
    public partial IMviAsyncCommand RenameCommand { get; }
}
/// <summary>只由测试明确排空的确定性 UI 调度器。</summary>
internal sealed class QueueUiDispatcher : IMviUiDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();
    /// <summary>排队但不立即执行。</summary>
    public void Post(Action action) => _queue.Enqueue(action);
    /// <summary>在测试指定的线程完整执行回调。</summary>
    internal void Drain() { while (_queue.TryDequeue(out Action? action)) action(); }
}
/// <summary>原有事件和命令测试共用的同步调度探针。</summary>
internal sealed class RecordingUiDispatcher : IMviUiDispatcher
{
    private int _count;
    /// <summary>获取派发次数。</summary>
    public int PostedCount => _count;
    /// <summary>记录后执行。</summary>
    public void Post(Action action) { _count++; action(); }
}
