using System.Runtime.ExceptionServices;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Store;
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
    internal async ValueTask<MviExecutionResult> InvokeAsync(TIntent intent, MviStore<TState, TIntent>.Context context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_middlewares.Length == 0)
        {
            await InvokeHandlerAsync(intent, context, token).ConfigureAwait(false);
            return MviExecutionResult.Completed;
        }
        var scope = new MiddlewareContext(context);
        await InvokeMiddlewareAsync(0, intent, scope, token).ConfigureAwait(false);
        if (scope.HandlerStarted) return MviExecutionResult.Completed;
        token.ThrowIfCancellationRequested();
        return MviExecutionResult.ShortCircuited;
    }

    internal sealed class Failures
    {
        internal Exception? Middleware;
        internal List<Exception>? Secondary;
    }

    private ValueTask InvokeHandlerAsync(TIntent intent, MviStore<TState, TIntent>.Context context, CancellationToken token)
    {
        Task completion = Task.CompletedTask;
        try
        {
            var operation = _handler.HandleAsync(intent, context, token);
            if (operation.IsCompleted) return operation;
            completion = operation.AsTask();
            return new ValueTask(completion);
        }
        finally { context.TrackHandler(completion); }
    }

    private sealed class MiddlewareContext(MviStore<TState, TIntent>.Context context) : IMviMiddlewareContext<TState>
    {
        internal Failures Errors => context.Failures;
        public TState State => context.MiddlewareState;
        internal MviStore<TState, TIntent>.Context HandlerContext => context;
        internal bool HandlerStarted { get; set; }
    }
    private ValueTask InvokeAtAsync(int index, TIntent intent, MiddlewareContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (index == _middlewares.Length)
        {
            context.HandlerStarted = true;
            return InvokeHandlerAsync(intent, context.HandlerContext, token);
        }
        return InvokeMiddlewareAsync(index, intent, context, token);
    }

    private ValueTask InvokeMiddlewareAsync(int index, TIntent intent, MiddlewareContext context, CancellationToken token)
    {
        var step = new NextStep(() => InvokeAtAsync(index + 1, intent, context, token), context.Errors);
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
            ValueTask drain = step.CloseAsync(error);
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
        Exception? failure = null;
        try { await middleware.ConfigureAwait(false); }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            await step.CloseAsync(failure).ConfigureAwait(false);
        }
    }

    private sealed class NextStep(Func<ValueTask> invoke, Failures failures)
    {
        private readonly object _gate = new();
        private Task? _middleware;
        private Task<Task>? _started;
        private bool _closed;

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

            Task operation;
            try { operation = invoke().AsTask(); }
            catch (Exception error)
            {
                started.SetResult(Task.FromException(error));
                throw;
            }
            started.SetResult(operation);
            return new ValueTask(operation);
        }

        internal async ValueTask CloseAsync(Exception? failure)
        {
            Task<Task>? started;
            lock (_gate)
            {
                _closed = true;
                started = _started;
            }
            if (started is not null)
            {
                Task operation = await started.ConfigureAwait(false);
                try { await operation.ConfigureAwait(false); }
                catch (Exception primary)
                {
                    if (failure is not null && !ReferenceEquals(failure, primary))
                        (failures.Secondary ??= []).Add(failure);
                    throw;
                }
            }
            failures.Middleware = failure;
        }
    }
}
