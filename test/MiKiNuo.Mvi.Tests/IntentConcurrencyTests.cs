using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.Binding;
using MiKiNuo.Mvi.Binding.Command;
using MiKiNuo.Mvi.Binding.ViewModel;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using TUnit.Assertions;
using TUnit.Core;
using R3;

namespace MiKiNuo.Mvi.Tests;

internal abstract record Operation : IMviIntent
{
    /// <summary>模拟登录。</summary>
    /// <param name="Gate">登录完成信号。</param>
    internal sealed record Login(Task Gate) : Operation;
    internal sealed record Register : Operation;
    internal sealed record Reset : Operation;
    /// <summary>模拟不响应取消的检索。</summary>
    /// <param name="Result">检索结果。</param>
    internal sealed record Search(Task<string> Result) : Operation;
    /// <summary>按顺序追加明细。</summary>
    /// <param name="Result">明细内容。</param>
    internal sealed record Add(Task<string> Result) : Operation;
    /// <summary>追加提交时的数量。</summary>
    /// <param name="Amount">数量草稿。</param>
    internal sealed record Quantity(string Amount) : Operation;
    /// <summary>默认并行加载。</summary>
    /// <param name="Gate">加载完成信号。</param>
    internal sealed record Load(Task Gate) : Operation;
}

internal sealed partial class Operations : MviIntentHandler<CounterState, Operation>
{
    [MviHandle]
    private static Task Load(Operation.Load load) => load.Gate;

    [MviHandle(Concurrency = MviConcurrency.Sequential, Group = "Items")]
    private static void Append(Operation.Quantity item, IIntentContext<CounterState> context)
        => context.Reduce(new CounterMutation.Rename(context.State.Label + item.Amount));

    [MviHandle(Concurrency = MviConcurrency.Sequential, Group = "Items")]
    private static async Task Add(Operation.Add add, IIntentContext<CounterState> context)
    {
        string item = await add.Result;
        context.Reduce(new CounterMutation.Rename(context.State.Label + item));
    }

    [MviHandle(Concurrency = MviConcurrency.Latest)]
    private static async Task Search(Operation.Search search, IIntentContext<CounterState> context)
        => context.Reduce(new CounterMutation.Rename(await search.Result));

    [MviHandle(Concurrency = MviConcurrency.Drop, Group = "Account")]
    private static async Task Login(Operation.Login login, CancellationToken token)
    {
        await login.Gate;
        token.ThrowIfCancellationRequested();
    }

    [MviHandle(Concurrency = MviConcurrency.Drop, Group = "Account")]
    private static void Register(Operation.Register register, IIntentContext<CounterState> context)
        => context.Reduce(new CounterMutation.Increment());

    [MviHandle(Concurrency = MviConcurrency.Drop, Group = "Account")]
    private static void Reset(Operation.Reset reset, IIntentContext<CounterState> context)
        => context.Reduce(new CounterMutation.Increment());
}

internal sealed partial class OperationModel : MviViewModelBase<CounterState, Operation>
{
    [MviBind] public partial Task<string> Result { get; set; }
    [MviCommand(typeof(Operation.Search))] public partial IMviAsyncCommand SearchCommand { get; }
    [MviBind] public partial string Amount { get; set; }
    private bool Valid => Amount.Length > 0 && Amount != "0";
    [MviCommand(typeof(Operation.Quantity), CanExecuteProperty = nameof(Valid), ClearAfterCapture = [nameof(Amount)])]
    public partial IMviAsyncCommand AddCommand { get; }
}

/// <summary>由真实生成的 Handler 驱动 Store 调度。</summary>
public sealed class IntentConcurrencyTests
{
    /// <summary>清理输入时观察者失败不能吞掉已接纳业务。</summary>
    [Test] public async Task ClearFailureIsBindingOnlyAsync()
    {
        using var errors = new MviErrorStream();
        string? source = null;
        using var subscription = errors.Errors.Subscribe(error => source = error.Source);
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), errorStream: errors);
        using OperationModel model = new(store) { Amount = "5" };
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.Amount)) throw new InvalidOperationException(); };
        await model.AddCommand.ExecuteAsync(null);
        await Assert.That(store.CurrentState.Label).IsEqualTo("5");
        await Assert.That(source).IsEqualTo("Binding");
    }
    /// <summary>通知在返回时就占用并发组，不能事后丢单。</summary>
    [Test] public async Task PostsReservePolicyBeforeReturningAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), sequentialCapacity: 1);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Assert.That(store.TryPost(new Operation.Login(gate.Task))).IsTrue();
            await Assert.That(store.TryPost(new Operation.Register())).IsFalse();
            await Assert.That(store.TryPost(new Operation.Add(gate.Task))).IsTrue();
            await Assert.That(store.TryPost(new Operation.Quantity("2"))).IsTrue();
            await Assert.That(store.TryPost(new Operation.Quantity("3"))).IsFalse();
            await Assert.That(store.TryPost(new Operation.Search(gate.Task))).IsTrue();
            await store.DispatchAsync(new Operation.Search(Task.FromResult("new")));
        }
        finally { gate.SetResult("1"); }
        await Assert.That(SpinWait.SpinUntil(() => store.CurrentState.Label == "new12", 5000)).IsTrue();
    }
    /// <summary>执行名额不足时保留数量，不展示进度。</summary>
    [Test] public async Task NoExecutionSlotPreservesDraftAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), maxConcurrentIntents: 1);
        using OperationModel model = new(store) { Amount = "5" };
        var gate = TestCheck.Signal();
        var load = store.DispatchAsync(new Operation.Load(gate.Task));
        bool notified = false;
        model.AddCommand.PropertyChanged += (_, _) => notified = true;
        try
        {
            await TestCheck.ThrowsAsync<MviCapacityExceededException>(() => model.AddCommand.ExecuteAsync(null).AsTask());
            await Assert.That(model.Amount).IsEqualTo("5");
            await Assert.That(notified).IsFalse();
        }
        finally { gate.SetResult(); await load; }
    }
    /// <summary>只清理已入队的数量，保留条件失败和队列满时的输入。</summary>
    [Test] public async Task QueueCapturesQuantityOnlyOnAdmissionAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), sequentialCapacity: 1);
        using OperationModel model = new(store) { Amount = "0" };
        await Assert.That(await model.AddCommand.ExecuteAsync(null)).IsEqualTo(MviExecutionResult.CannotExecute);
        await Assert.That(model.Amount).IsEqualTo("0");
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = store.DispatchAsync(new Operation.Add(gate.Task));
        model.Amount = "5";
        var queued = model.AddCommand.ExecuteAsync(null);
        try
        {
            await Assert.That(model.Amount).IsEqualTo("");
            model.Amount = "8";
            await TestCheck.ThrowsAsync<MviCapacityExceededException>(() => model.AddCommand.ExecuteAsync(null).AsTask());
            await Assert.That(model.Amount).IsEqualTo("8");
        }
        finally { gate.SetResult("A"); await first; await queued; }
        await Assert.That(store.CurrentState.Label).IsEqualTo("A5");
    }
    /// <summary>并行加载占用独立名额，失败后释放名额和组。</summary>
    [Test] public async Task ParallelAndDropReleaseCapacityOnFailureAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), maxConcurrentIntents: 2);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = store.DispatchAsync(new Operation.Load(gate.Task));
        try
        {
            await store.DispatchAsync(new Operation.Load(Task.CompletedTask));
            var failed = new Operation.Login(Task.FromException(new InvalidOperationException()));
            await TestCheck.ThrowsAsync<InvalidOperationException>(() => store.DispatchAsync(failed).AsTask());
            await Assert.That(await store.DispatchAsync(new Operation.Reset())).IsEqualTo(MviExecutionResult.Completed);
        }
        finally { gate.SetResult(); }
        await first;
    }

    /// <summary>取消等待者归还排队容量，释放取消等待者但等待在途操作。</summary>
    [Test] public async Task SequentialQueueIsBoundedAndDrainedAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(),
            maxConcurrentIntents: 1, sequentialCapacity: 1);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = store.DispatchAsync(new Operation.Add(gate.Task)).AsTask();
        using var cancel = new CancellationTokenSource();
        var next = new Operation.Add(Task.FromResult("B"));
        Task release;
        try
        {
            var waiting = store.DispatchAsync(next, cancel.Token).AsTask();
            await TestCheck.ThrowsAsync<MviCapacityExceededException>(() => store.DispatchAsync(next).AsTask());
            cancel.Cancel();
            await TestCheck.ThrowsAsync<OperationCanceledException>(() => waiting);
            var pending = store.DispatchAsync(next).AsTask();
            release = store.DisposeAsync().AsTask();
            await TestCheck.ThrowsAsync<ObjectDisposedException>(() => store.DispatchAsync(next).AsTask());
            await TestCheck.ThrowsAsync<OperationCanceledException>(() => pending);
            await Assert.That(release.IsCompleted).IsFalse();
        }
        finally { gate.SetException(new InvalidOperationException()); }
        await TestCheck.ThrowsAsync<InvalidOperationException>(() => first);
        await release;
    }

    /// <summary>队中取消只归还排队名额，队首退出后把唯一执行名额交给下一项。</summary>
    [Test] public async Task SequentialCancellationPreservesExecutionSlotAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(),
            maxConcurrentIntents: 1, sequentialCapacity: 2);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = store.DispatchAsync(new Operation.Add(gate.Task));
        using var cancel = new CancellationTokenSource();
        var middle = store.DispatchAsync(new Operation.Quantity("B"), cancel.Token).AsTask();
        var last = store.DispatchAsync(new Operation.Quantity("C"));
        var load = new Operation.Load(Task.CompletedTask);
        try
        {
            cancel.Cancel();
            await TestCheck.ThrowsAsync<OperationCanceledException>(() => middle);
            await TestCheck.ThrowsAsync<MviCapacityExceededException>(() => store.DispatchAsync(load).AsTask());
            await Assert.That(last.IsCompleted).IsFalse();
        }
        finally { gate.SetResult("A"); }
        await first;
        await last;
        await Assert.That(store.CurrentState.Label).IsEqualTo("AC");
        await Assert.That(await store.DispatchAsync(load)).IsEqualTo(MviExecutionResult.Completed);
    }

    /// <summary>排队不等于完成，按接纳顺序处理。</summary>
    [Test] public async Task SequentialWaitsForEarlierItemsAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer());
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = store.DispatchAsync(new Operation.Add(gate.Task));
        var second = store.DispatchAsync(new Operation.Add(Task.FromResult("B")));
        var third = store.DispatchAsync(new Operation.Add(Task.FromResult("C")));
        try { await Assert.That(third.IsCompleted).IsFalse(); }
        finally { gate.SetResult("A"); }
        await first;
        await second;
        await third;
        await Assert.That(store.CurrentState.Label).IsEqualTo("ABC");
    }

    /// <summary>被替换的检索晚到失败时，调用方和错误流得到同一主异常。</summary>
    [Test] public async Task LatestPreservesLateFailureAsync()
    {
        using var errors = new MviErrorStream();
        List<MviError> reports = [];
        using var subscription = errors.Errors.Subscribe(reports.Add);
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), errorStream: errors);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = store.DispatchAsync(new Operation.Search(gate.Task)).AsTask();
        var failure = new FormatException("late failure");
        try { await store.DispatchAsync(new Operation.Search(Task.FromResult("new"))); }
        finally { gate.SetException(failure); }
        var actual = await TestCheck.ThrowsAsync<FormatException>(() => old);
        await Assert.That(actual).IsSameReferenceAs(failure);
        await Assert.That(reports.Single().Exception).IsSameReferenceAs(failure);
        await Assert.That(store.CurrentState.Label).IsEqualTo("new");
    }

    /// <summary>晚到的旧结果不能提交。</summary>
    [Test] public async Task LatestRejectsStaleCommitAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer());
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using OperationModel model = new(store) { Result = gate.Task };
        var old = model.SearchCommand.ExecuteAsync(null).AsTask();
        try
        {
            model.Result = Task.FromResult("new");
            await Assert.That(model.SearchCommand.CanExecute(null)).IsTrue();
            await Assert.That(await model.SearchCommand.ExecuteAsync(null)).IsEqualTo(MviExecutionResult.Completed);
            await Assert.That(model.SearchCommand.IsRunning).IsTrue();
        }
        finally { gate.SetResult("old"); }
        try { await old; } catch (OperationCanceledException) { }
        await Assert.That(store.CurrentState.Label).IsEqualTo("new");
        await Assert.That(old.IsCanceled).IsTrue();
        await Assert.That(model.SearchCommand.IsRunning).IsFalse();
    }

    /// <summary>同组拒绝优先于容量检查，不影响其他实例。</summary>
    [Test] public async Task DropIsLocalToStoreAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer(), maxConcurrentIntents: 1);
        await using var other = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var login = store.DispatchAsync(new Operation.Login(gate.Task));
        try
        {
            await Assert.That(await store.DispatchAsync(new Operation.Register())).IsEqualTo(MviExecutionResult.Dropped);
            await Assert.That(await store.DispatchAsync(new Operation.Reset())).IsEqualTo(MviExecutionResult.Dropped);
            await Assert.That(store.CurrentState).IsEqualTo(new CounterState());
            await Assert.That(await other.DispatchAsync(new Operation.Reset())).IsEqualTo(MviExecutionResult.Completed);
        }
        finally { gate.SetResult(); }
        await Assert.That(await login).IsEqualTo(MviExecutionResult.Completed);
        await Assert.That(await store.DispatchAsync(new Operation.Register())).IsEqualTo(MviExecutionResult.Completed);
    }
}
