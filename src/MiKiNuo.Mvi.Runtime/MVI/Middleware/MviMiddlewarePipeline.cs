using System.Runtime.ExceptionServices;
using System.Threading.Tasks.Sources;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
namespace MiKiNuo.Mvi.Runtime.MVI.Middleware;
/// <summary>冻结中间件次序，并对每次派发提供独立的逐层 nextStep 生命周期防护。</summary>
/// <typeparam name="TState">组件状态。</typeparam>
/// <typeparam name="TIntent">组件意图。</typeparam>
internal sealed class MviMiddlewarePipeline<TState, TIntent>
    where TState : IMviState where TIntent : IMviIntent
{
    private readonly IMviMiddleware<TState, TIntent>[] _middlewares;
    private readonly IIntentHandler<TIntent, TState> _handler;
    internal MviMiddlewarePipeline(IReadOnlyList<IMviMiddleware<TState, TIntent>>? middlewares, IIntentHandler<TIntent, TState> handler)
    {
        _middlewares = middlewares?.ToArray() ?? [];
        _handler = handler;
        if (_middlewares.Any(static item => item is null)) throw new ArgumentException("中间件不能包含 null。", nameof(middlewares));
    }
    internal async ValueTask<MviExecutionResult> InvokeAsync(TIntent intent, IIntentContext<TState> context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_middlewares.Length == 0)
        {
            await _handler.HandleAsync(intent, context, token).ConfigureAwait(false);
            return MviExecutionResult.Completed;
        }
        var scope = new MiddlewareContext(context);
        await InvokeMiddlewareAsync(0, intent, scope, token).ConfigureAwait(false);
        if (scope.HandlerStarted) return MviExecutionResult.Completed;
        token.ThrowIfCancellationRequested();
        return MviExecutionResult.ShortCircuited;
    }

    private sealed class MiddlewareContext(IIntentContext<TState> context) : IMviMiddlewareContext<TState>
    {
        public TState State => context.State;
        internal IIntentContext<TState> HandlerContext => context;
        internal bool HandlerStarted { get; set; }
    }
    private ValueTask InvokeAtAsync(int index, TIntent intent, MiddlewareContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (index == _middlewares.Length)
        {
            context.HandlerStarted = true;
            return _handler.HandleAsync(intent, context.HandlerContext, token);
        }
        return InvokeMiddlewareAsync(index, intent, context, token);
    }

    private ValueTask InvokeMiddlewareAsync(int index, TIntent intent, MiddlewareContext context, CancellationToken token)
    {
        var step = new NextStep(() => InvokeAtAsync(index + 1, intent, context, token));
        Task middleware;
        try
        {
            ValueTask result = _middlewares[index].InvokeAsync(intent, context, step.Invoke, token);
            if (result.IsCompleted)
                step.Seal();
            middleware = result.AsTask();
        }
        catch (Exception error)
        {
            ValueTask drain = step.CloseAsync(middlewareSucceeded: false);
            if (drain.IsCompletedSuccessfully)
            {
                drain.GetAwaiter().GetResult();
                throw;
            }
            return FailAfterDrainAsync(drain, error);
        }
        step.TrackMiddleware(middleware);
        return CompleteMiddlewareAsync(middleware, step);
    }

    private static async ValueTask FailAfterDrainAsync(ValueTask drain, Exception error)
    {
        await drain.ConfigureAwait(false);
        ExceptionDispatchInfo.Throw(error);
    }

    private static async ValueTask CompleteMiddlewareAsync(Task middleware, NextStep step)
    {
        bool middlewareSucceeded = false;
        try
        {
            await middleware.ConfigureAwait(false);
            middlewareSucceeded = true;
        }
        finally
        {
            await step.CloseAsync(middlewareSucceeded).ConfigureAwait(false);
        }
    }

    private sealed class NextStep(Func<ValueTask> invoke) : IValueTaskSource
    {
        private readonly object _gate = new();
        private Task? _middleware;
        private Task<Task>? _started;
        private Task _operation = Task.CompletedTask;
        private bool _closed;
        private int _observed;

        internal void TrackMiddleware(Task middleware) => Volatile.Write(ref _middleware, middleware);

        internal void Seal()
        {
            lock (_gate)
                _closed = true;
        }

        internal ValueTask Invoke()
        {
            TaskCompletionSource<Task> started;
            lock (_gate)
            {
                if (_closed || Volatile.Read(ref _middleware)?.IsCompleted == true)
                    throw new InvalidOperationException("中间件结束后不能调用 nextStep。");
                if (_started is not null)
                    throw new InvalidOperationException("同一次中间件不能重复调用 nextStep。");

                // 先登记续步，再运行下游业务。即使中间件同时退出，派发也能等待它结束。
                started = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _started = started.Task;
            }

            try { _operation = invoke().AsTask(); }
            finally { started.SetResult(_operation); }
            return _operation.IsCompletedSuccessfully ? ValueTask.CompletedTask : new ValueTask(this, token: 0);
        }

        internal async ValueTask CloseAsync(bool middlewareSucceeded)
        {
            Task<Task>? started;
            lock (_gate)
            {
                _closed = true;
                started = _started;
            }
            if (started is null) return;

            Task operation = await started.ConfigureAwait(false);
            // 中间件已消费的异常由中间件处理；否则报告续步失败，并优先保留中间件自身的异常。
            try { await operation.ConfigureAwait(false); }
            catch when (!middlewareSucceeded || Volatile.Read(ref _observed) != 0) { }
        }

        ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _operation.Status switch
        {
            TaskStatus.RanToCompletion => ValueTaskSourceStatus.Succeeded,
            TaskStatus.Canceled => ValueTaskSourceStatus.Canceled,
            TaskStatus.Faulted => ValueTaskSourceStatus.Faulted,
            _ => ValueTaskSourceStatus.Pending
        };

        void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            // await 与 AsTask 都会登记续步，此时即已接管其结果。
            Volatile.Write(ref _observed, 1);
            var awaiter = _operation.ConfigureAwait((flags & ValueTaskSourceOnCompletedFlags.UseSchedulingContext) != 0).GetAwaiter();
            if ((flags & ValueTaskSourceOnCompletedFlags.FlowExecutionContext) != 0)
                awaiter.OnCompleted(() => continuation(state));
            else
                awaiter.UnsafeOnCompleted(() => continuation(state));
        }

        void IValueTaskSource.GetResult(short token)
        {
            Volatile.Write(ref _observed, 1);
            _operation.GetAwaiter().GetResult();
        }
    }
}
