using System.Threading.Tasks.Sources;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Runtime.MVI.Reducer;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Store;
using MiKiNuo.Mvi.Runtime.MVI.Middleware;
using R3;
using TUnit.Assertions;
using TUnit.Core;
namespace MiKiNuo.Mvi.Tests;
/// <summary>中间件围绕真实 Handler 执行且禁止重复 nextStep。</summary>
public sealed class MiddlewarePipelineTests
{
    /// <summary>中间件收尾前，处理器已不能提交状态或发送界面信号。</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task HandlerContextExpiresBeforeMiddlewareCleanupAsync(bool asynchronous)
    {
        IIntentContext<CounterState>? captured = null;
        var gate = TestCheck.Signal();
        await using var store = TestCheck.Store(new((context, _) =>
        {
            captured = context;
            return asynchronous ? new ValueTask(gate.Task) : ValueTask.CompletedTask;
        }), [new Middleware(async next =>
        {
            await next();
            var mutation = new CounterMutation.Increment();
            await Assert.That(captured!.TryReduce(_ => true, mutation)).IsFalse();
            await TestCheck.ThrowsAsync<InvalidOperationException>(() => { captured.Reduce(mutation); return Task.CompletedTask; });
            await TestCheck.ThrowsAsync<InvalidOperationException>(() => { captured.Emit("late"); return Task.CompletedTask; });
        })]);
        var dispatch = store.DispatchAsync(new CounterIntent.Run());
        gate.SetResult();
        await dispatch;
    }

    /// <summary>审计清理失败不会覆盖业务异常。</summary>
    [Test] public async Task CleanupFailureIsSecondaryAsync()
    {
        using var stream = new MviErrorStream();
        List<MviError> reports = [];
        using var subscription = stream.Errors.Subscribe(reports.Add);
        var failure = new FormatException("handler");
        var cleanup = new InvalidOperationException("audit");
        await using var store = TestCheck.Store(new((_, _) => throw failure), [new Middleware(async next =>
        {
            try { await next(); }
            finally { throw cleanup; }
        })], errorStream: stream);
        var actual = await TestCheck.ThrowsAsync<FormatException>(() => store.DispatchAsync(new CounterIntent.Run()).AsTask());
        await Assert.That(actual).IsSameReferenceAs(failure);
        await Assert.That(reports.Count).IsEqualTo(2);
        await Assert.That(reports.Single(error => !error.IsSecondary).Exception).IsSameReferenceAs(failure);
        await Assert.That(reports.Single(error => error.IsSecondary).Exception).IsSameReferenceAs(cleanup);
    }
    /// <summary>验证进入与退出的顺序。</summary>
    [Test] public async Task PipelineWrapsHandlerInOrderAsync()
    {
        List<string> calls = [];
        await using var store = TestCheck.Store(new((context, _) =>
        { calls.Add("handler"); context.Reduce(new CounterMutation.Increment()); return ValueTask.CompletedTask; }),
        [new Probe("A", calls), new Probe("B", calls)]);
        await store.DispatchAsync(new CounterIntent.Run());
        await Assert.That(string.Join(",", calls)).IsEqualTo("A+,B+,handler,B-,A-");
    }
    /// <summary>重入 nextStep 不会重复执行业务。</summary>
    [Test] public async Task CallingNextTwiceFailsWithoutSecondCommitAsync()
    {
        await using var store = TestCheck.Store(middlewares: [new Twice()]);
        await TestCheck.ThrowsAsync<InvalidOperationException>(() => store.DispatchAsync(new CounterIntent.Increment()).AsTask());
        await Assert.That(store.CurrentState.Count).IsEqualTo(1);
    }
    /// <summary>可完全拒绝输入，不触发状态转换。</summary>
    [Test] public async Task MiddlewareCanRejectBeforeHandlerAsync()
    {
        await using var store = TestCheck.Store(middlewares: [new Middleware(next => next()), new Reject()]);
        await Assert.That(await store.DispatchAsync(new CounterIntent.Increment())).IsEqualTo(MviExecutionResult.ShortCircuited);
        await Assert.That(store.CurrentState.Count).IsEqualTo(0);
    }
    /// <summary>中间件结束前已取消，不能把取消报告为正常短路。</summary>
    [Test] public async Task CancellationBeforeShortCircuitPropagatesAsync()
    {
        using CancellationTokenSource caller = new();
        await using var store = TestCheck.Store(middlewares: [new Middleware(_ =>
        {
            caller.Cancel();
            return ValueTask.CompletedTask;
        })]);
        await TestCheck.ThrowsAsync<OperationCanceledException>(() => store.DispatchAsync(new CounterIntent.Increment(), caller.Token).AsTask());
        await Assert.That(store.CurrentState.Count).IsEqualTo(0);
    }
    /// <summary>保存的续步在派发完成后不能启动 Handler。</summary>
    [Test] public async Task NextCannotStartAfterDispatchCompletesAsync()
    {
        int handlerCalls = 0;
        MviNext? saved = null;
        await using var store = TestCheck.Store(new((_, _) => { handlerCalls++; return ValueTask.CompletedTask; }),
            [new Middleware(next => { saved = next; return ValueTask.CompletedTask; })]);

        await store.DispatchAsync(new CounterIntent.Run());

        await TestCheck.ThrowsAsync<InvalidOperationException>(() => saved!().AsTask());
        await Assert.That(handlerCalls).IsEqualTo(0);
    }
    /// <summary>中间件结果已完成时，消费结果期间的重入调用也会被拒绝。</summary>
    [Test] public async Task NextCannotStartWhenReadingCompletedMiddlewareResultAsync()
    {
        int handlerCalls = 0;
        InvalidOperationException? rejection = null;
        await using var store = TestCheck.Store(new((_, _) => { handlerCalls++; return ValueTask.CompletedTask; }),
            [new Middleware(next => new ValueTask(new CompletedMiddlewareResult(() =>
            {
                try { _ = next().AsTask(); }
                catch (InvalidOperationException error) { rejection = error; }
            }), token: 0))]);

        await store.DispatchAsync(new CounterIntent.Run());

        await Assert.That(handlerCalls).IsEqualTo(0);
        await Assert.That(rejection).IsNotNull();
    }
    /// <summary>内层中间件退出后即失效，即便外层仍在运行。</summary>
    [Test] public async Task InnerNextCannotStartWhileOuterMiddlewareFinishesAsync()
    {
        int handlerCalls = 0;
        MviNext? saved = null;
        await using var store = TestCheck.Store(new((_, _) => { handlerCalls++; return ValueTask.CompletedTask; }),
        [
            new Middleware(async next =>
            {
                await next();
                await TestCheck.ThrowsAsync<InvalidOperationException>(() => saved!().AsTask());
            }),
            new Middleware(async next => { await Task.Yield(); saved = next; })
        ]);

        await store.DispatchAsync(new CounterIntent.Run());
        await Assert.That(handlerCalls).IsEqualTo(0);
    }
    /// <summary>已启动续步一直占用派发名额，关闭也会等待它结束。</summary>
    [Test] public async Task DiscardedNextHoldsDispatchSlotAndDelaysDisposalAsync()
    {
        TaskCompletionSource entered = TestCheck.Signal();
        TaskCompletionSource release = TestCheck.Signal();
        await using var store = TestCheck.Store(new(async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
        }), [new Middleware(DropNext)], capacity: 1);
        Task dispatch = store.DispatchAsync(new CounterIntent.Run()).AsTask();
        Task? disposal = null;

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(dispatch.IsCompleted).IsFalse();
            await TestCheck.ThrowsAsync<MviCapacityExceededException>(() => store.DispatchAsync(new CounterIntent.Increment()).AsTask());

            disposal = store.DisposeAsync().AsTask();
            await Assert.That(disposal.IsCompleted).IsFalse();
        }
        finally
        {
            release.TrySetResult();
            await dispatch.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await disposal!.WaitAsync(TimeSpan.FromSeconds(5));
    }
    /// <summary>中间件可直接返回续步的任务。</summary>
    [Test] public async Task MiddlewareCanReturnNextAsync()
    {
        TaskCompletionSource release = TestCheck.Signal();
        await using var store = TestCheck.Store(new(async (context, _) =>
        {
            await release.Task;
            context.Reduce(new CounterMutation.Increment());
        }), [new Middleware(next => next())]);
        Task dispatch = store.DispatchAsync(new CounterIntent.Run()).AsTask();

        release.SetResult();
        await dispatch.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(store.CurrentState.Count).IsEqualTo(1);
    }
    /// <summary>转换为 Task 的续步由 Store 排空，其失败可从转换后的 Task 获取。</summary>
    [Test] public async Task ConvertedNextTaskReportsFailureAfterDispatchDrainsAsync()
    {
        TaskCompletionSource release = TestCheck.Signal();
        var expected = new FormatException("handler");
        Task? converted = null;
        await using var store = TestCheck.Store(new(async (_, _) =>
        {
            await release.Task;
            throw expected;
        }), [new Middleware(next =>
        {
            converted = next().AsTask();
            return ValueTask.CompletedTask;
        })]);

        Task dispatch = store.DispatchAsync(new CounterIntent.Run()).AsTask();
        try { await Assert.That(dispatch.IsCompleted).IsFalse(); }
        finally { release.SetResult(); }

        await TestCheck.ThrowsAsync<FormatException>(() => dispatch.WaitAsync(TimeSpan.FromSeconds(5)));
        var caught = await TestCheck.ThrowsAsync<FormatException>(() => converted!.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.That(ReferenceEquals(expected, caught)).IsTrue();
    }
    /// <summary>中间件捕获后仍传播原始异常。</summary>
    [Test] public async Task MiddlewareCannotSuppressNextFailureAsync()
    {
        TaskCompletionSource release = TestCheck.Signal();
        var expected = new FormatException("handler");
        Exception? caught = null;
        await using var store = TestCheck.Store(new(async (_, _) =>
        {
            await release.Task;
            throw expected;
        }), [new Middleware(async next =>
        {
            try { await next(); }
            catch (FormatException error) { caught = error; }
        })]);
        Task dispatch = store.DispatchAsync(new CounterIntent.Run()).AsTask();

        release.SetResult();
        await TestCheck.ThrowsAsync<FormatException>(() => dispatch.WaitAsync(TimeSpan.FromSeconds(5)));

        await Assert.That(ReferenceEquals(expected, caught)).IsTrue();
    }
    /// <summary>同步中间件仍可捕获调用续步时由内层同步抛出的异常。</summary>
    [Test] public async Task MiddlewareCannotSuppressSynchronousInnerMiddlewareFailureAsync()
    {
        var expected = new FormatException("middleware");
        Exception? caught = null;
        await using var store = TestCheck.Store(middlewares:
        [
            new Middleware(next =>
            {
                try { return next(); }
                catch (FormatException error) { caught = error; return ValueTask.CompletedTask; }
            }),
            new Middleware(_ => throw expected)
        ]);

        await TestCheck.ThrowsAsync<FormatException>(() => store.DispatchAsync(new CounterIntent.Increment()).AsTask());

        await Assert.That(ReferenceEquals(expected, caught)).IsTrue();
        await Assert.That(store.CurrentState.Count).IsEqualTo(0);
    }
    /// <summary>中间件同步失败时，仍会等待另一线程已经进入的续步。</summary>
    [Test] public async Task MiddlewareFailureWaitsForConcurrentNextAsync()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var expected = new FormatException("middleware");
        Task? downstream = null;
        await using var store = TestCheck.Store(new((_, _) =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(5), CancellationToken.None)) throw new TimeoutException("Handler 未被释放。");
            return ValueTask.CompletedTask;
        }), [new Middleware(next =>
        {
            downstream = Task.Run(() => next().AsTask());
            if (!entered.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Handler 未启动。");
            throw expected;
        })]);
        Task dispatch = store.DispatchAsync(new CounterIntent.Run()).AsTask();

        try { await Assert.That(dispatch.IsCompleted).IsFalse(); }
        finally
        {
            release.Set();
            await downstream!.WaitAsync(TimeSpan.FromSeconds(5));
        }

        var caught = await TestCheck.ThrowsAsync<FormatException>(() => dispatch.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.That(ReferenceEquals(expected, caught)).IsTrue();
    }
    /// <summary>中间件丢弃续步时，派发调用者仍能获得 Handler 的异常。</summary>
    [Test] public async Task DiscardedNextReportsHandlerFailureAsync()
    {
        TaskCompletionSource release = TestCheck.Signal();
        var expected = new FormatException("handler");
        await using var store = TestCheck.Store(new(async (_, _) =>
        {
            await release.Task;
            throw expected;
        }), [new Middleware(DropNext)]);
        Task dispatch = store.DispatchAsync(new CounterIntent.Run()).AsTask();

        release.SetResult();
        var caught = await TestCheck.ThrowsAsync<FormatException>(() => dispatch.WaitAsync(TimeSpan.FromSeconds(5)));

        await Assert.That(ReferenceEquals(expected, caught)).IsTrue();
    }
    /// <summary>公开中间件契约支持 nextStep 命名实参，并保持一次顺序调用。</summary>
    [Test] public async Task MiddlewareAcceptsNextStepNamedArgumentAsync()
    {
        List<string> calls = [];
        IMviMiddleware<CounterState, CounterIntent> middleware = new Probe("A", calls);
        await middleware.InvokeAsync(
            intent: new CounterIntent.Run(),
            context: new ReadOnlyContext(),
            nextStep: () => { calls.Add("terminal"); return ValueTask.CompletedTask; },
            cancellationToken: default);
        await Assert.That(string.Join(",", calls)).IsEqualTo("A+,terminal,A-");
    }
    private sealed class ReadOnlyContext : IMviMiddlewareContext<CounterState>
    {
        /// <inheritdoc/>
        public CounterState State => CounterState.Initial;
    }
    private sealed class Probe : IMviMiddleware<CounterState, CounterIntent>
    {
        private readonly string _name;
        private readonly List<string> _calls;

        /// <summary>初始化用于记录中间件调用顺序的探针。</summary>
        /// <param name="name">当前中间件的记录名称。</param>
        /// <param name="calls">用于保存调用顺序的共享记录集合。</param>
        public Probe(string name, List<string> calls)
        {
            _name = name;
            _calls = calls;
        }

        /// <summary>记录管线顺序。</summary>
        public async ValueTask InvokeAsync(
            CounterIntent intent,
            IMviMiddlewareContext<CounterState> context,
            MviNext nextStep,
            CancellationToken cancellationToken)
        {
            _calls.Add(_name + "+");
            await nextStep();
            _ = context.State;
            _calls.Add(_name + "-");
        }
    }
    private sealed class Twice : IMviMiddleware<CounterState, CounterIntent>
    {
        /// <summary>模拟错误的重复调用。</summary>
        public async ValueTask InvokeAsync(CounterIntent intent, IMviMiddlewareContext<CounterState> context, MviNext nextStep, CancellationToken cancellationToken) { await nextStep(); await nextStep(); }
    }
    private sealed class Reject : IMviMiddleware<CounterState, CounterIntent>
    {
        /// <summary>明确拒绝。</summary>
        public ValueTask InvokeAsync(CounterIntent intent, IMviMiddlewareContext<CounterState> context, MviNext nextStep, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
    private static ValueTask DropNext(MviNext next)
    {
#pragma warning disable CA2012 // 模拟中间件启动续步后直接返回。
        _ = next();
#pragma warning restore CA2012
        return ValueTask.CompletedTask;
    }
    private sealed class Middleware : IMviMiddleware<CounterState, CounterIntent>
    {
        private readonly Func<MviNext, ValueTask> _invoke;
        internal Middleware(Func<MviNext, ValueTask> invoke) => _invoke = invoke;

        /// <summary>执行测试指定的续步行为。</summary>
        public ValueTask InvokeAsync(CounterIntent intent, IMviMiddlewareContext<CounterState> context, MviNext nextStep, CancellationToken cancellationToken)
            => _invoke(nextStep);
    }

    /// <summary>在读取完成结果时执行指定的回调。</summary>
    /// <param name="onGetResult">读取完成结果时执行的回调。</param>
    private sealed class CompletedMiddlewareResult(Action onGetResult) : IValueTaskSource
    {
        ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => ValueTaskSourceStatus.Succeeded;

        void IValueTaskSource.GetResult(short token) => onGetResult();

        void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => throw new NotSupportedException("The middleware result is already complete.");
    }
}
