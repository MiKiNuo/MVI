using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using TUnit.Assertions;
using TUnit.Core;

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
    /// <summary>默认并行加载。</summary>
    /// <param name="Gate">加载完成信号。</param>
    internal sealed record Load(Task Gate) : Operation;
}

internal sealed partial class Operations : MviIntentHandler<CounterState, Operation>
{
    [MviHandle]
    private static Task Load(Operation.Load load) => load.Gate;

    [MviHandle(Concurrency = MviConcurrency.Sequential)]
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

/// <summary>由真实生成的 Handler 驱动 Store 调度。</summary>
public sealed class IntentConcurrencyTests
{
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

    /// <summary>晚到的旧结果不能提交。</summary>
    [Test] public async Task LatestRejectsStaleCommitAsync()
    {
        await using var store = new MviStore<CounterState, Operation>(new(), new Operations(), new CounterReducer());
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = store.DispatchAsync(new Operation.Search(gate.Task)).AsTask();
        try { await store.DispatchAsync(new Operation.Search(Task.FromResult("new"))); }
        finally { gate.SetResult("old"); }
        try { await old; } catch (OperationCanceledException) { }
        await Assert.That(store.CurrentState.Label).IsEqualTo("new");
        await Assert.That(old.IsCanceled).IsTrue();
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
