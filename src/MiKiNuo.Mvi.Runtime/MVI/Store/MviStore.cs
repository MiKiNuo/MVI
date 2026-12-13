using System.Threading.Channels;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.Mutation;
using MiKiNuo.Mvi.Abstractions.MVI.State;
using MiKiNuo.Mvi.Runtime.MVI.Intent;
using MiKiNuo.Mvi.Runtime.MVI.Middleware;
using MiKiNuo.Mvi.Runtime.MVI.Reducer;
using R3;
namespace MiKiNuo.Mvi.Runtime.MVI.Store;
/// <summary>
/// 单一 Handler/Mutation 内核：意图经中间件进入 Handler，只有 Reduce 能提交状态。
/// 锁只覆盖守卫、纯 Reducer 与提交，不跨 await，不在锁内调用状态订阅者。
/// 所有准入路径（派发与通知）都汇入 ExecuteAsync，由其 finally 统一释放执行容量；新增入口必须沿用此漏斗。
/// </summary>
/// <typeparam name="TState">不可变状态。</typeparam>
/// <typeparam name="TIntent">本组件意图。</typeparam>
public sealed class MviStore<TState, TIntent> : IMviStore<TState, TIntent>, IDisposable, IAsyncDisposable
    where TState : IMviState where TIntent : IMviIntent
{
    private readonly object _gate = new();
    internal ErrorTarget Target { get; }
    private readonly IMviReducer<TState> _reducer;
    private readonly MviMiddlewarePipeline<TState, TIntent> _pipeline;
    private readonly ReactiveProperty<TState> _states;
    private readonly Observable<TState> _stateStream;
    private readonly Queue<(TState State, Effect? Signal)> _publications = new();
    private readonly Subject<Effect> _effects = new();
    private long _sequence;
    private sealed record Effect(long Sequence, object Value, Type Intent);
    private readonly Channel<TIntent> _notifications;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _notificationWorker;
    private readonly SemaphoreSlim _executionSlots;
    private readonly IIntentHandler<TIntent, TState> _handler;
    private readonly HashSet<object> _busy = new();
    internal event Action<object>? DropChanged;
    internal object? DropKey(Type intentType)
    {
        var (policy, group) = _handler.GetConcurrency(intentType);
        return policy == MviConcurrency.Drop ? (object?)group ?? intentType : null;
    }
    internal bool IsBusy(object key) { lock (_gate) return _busy.Contains(key); }
    private readonly Dictionary<object, Context> _latest = new();
    private readonly Dictionary<object, LinkedList<TaskCompletionSource>> _queues = new();
    private readonly int _sequentialCapacity;
    private TState _current;
    private int _active;
    private bool _stopping;
    private bool _publishing;
    private Task? _cancellation;
    private Task? _disposeTask;

    /// <summary>创建独占 Handler 的组件 Store；不会拥有注入的 Handler、Reducer 或中间件。</summary>
    /// <param name="initialState">初始不可变状态。</param>
    /// <param name="handler">唯一业务处理器。</param>
    /// <param name="reducer">纯状态转换器。</param>
    /// <param name="middlewares">按顺序执行的中间件。</param>
    /// <param name="notificationCapacity">等待通知数量上限。</param>
    /// <param name="maxConcurrentIntents">实际在途 Handler 数量上限，含网络等待。</param>
    /// <param name="errorStream">借用的错误流。</param>
    /// <param name="componentType">所属组件类型。</param>
    /// <param name="instanceId">组件实例标识。</param>
    /// <param name="sequentialCapacity">每个串行范围的等待数量上限，不含正在执行的操作。</param>
    public MviStore(TState initialState, IIntentHandler<TIntent, TState> handler, IMviReducer<TState> reducer,
        IReadOnlyList<IMviMiddleware<TState, TIntent>>? middlewares = null,
        int notificationCapacity = 64, int maxConcurrentIntents = 64,
        MviErrorStream? errorStream = null, Type? componentType = null, Guid? instanceId = null,
        int sequentialCapacity = 64)
    {
        ArgumentNullException.ThrowIfNull(initialState);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(reducer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(notificationCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrentIntents);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequentialCapacity);
        _sequentialCapacity = sequentialCapacity;
        Target = new(errorStream, componentType, instanceId);
        _current = initialState;
        _reducer = reducer;
        _handler = handler;
        _executionSlots = new(maxConcurrentIntents, maxConcurrentIntents);
        _pipeline = new(middlewares, handler);
        _states = new(initialState);
        _stateStream = _states.AsObservable();
        _notifications = Channel.CreateBounded<TIntent>(new BoundedChannelOptions(notificationCapacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        try
        {
            if (handler is IMviIntentSinkAttachable<TIntent> attachable) attachable.Attach(this);
        }
        catch
        {
            _states.Dispose(); _lifetime.Dispose(); _executionSlots.Dispose();
            throw;
        }
        _notificationWorker = Task.Run(ProcessNotificationsAsync);
    }
    /// <summary>获取最新已提交状态，不等待 UI 投影。</summary>
    public TState CurrentState { get { lock (_gate) return _current; } }
    /// <summary>获取按提交顺序发布且不暴露写入能力的状态流。</summary>
    public Observable<TState> States => _stateStream;
    /// <summary>派发并等待该 Handler 显式等待的完整业务链；容量不足时明确拒绝。</summary>
    /// <param name="intent">已捕获的输入快照。</param>
    /// <param name="cancellationToken">协作式取消标记。</param>
    /// <returns>本次操作的完成任务。</returns>
    /// <exception cref="MviCapacityExceededException">在途 Handler 已达上限。</exception>
    /// <exception cref="ObjectDisposedException">Store 已停止准入。</exception>
    public ValueTask<MviExecutionResult> DispatchAsync(TIntent intent, CancellationToken cancellationToken = default)
        => DispatchCore(intent, cancellationToken, false);

    internal async ValueTask<TResponse> RequestAsync<TResponse>(TIntent intent, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(intent);
        RequestContext<TResponse> context = new(this, intent.GetType());
        var result = await DispatchCore(intent, token, false, context: context).ConfigureAwait(false);
        if (result != MviExecutionResult.Completed) throw new Mediator.MviRequestRejectedException(result);
        return context.Response;
    }

    internal ValueTask<MviExecutionResult> DispatchCore(TIntent intent, CancellationToken cancellationToken, bool reserved, Action? admitted = null, Context? context = null)
    {
        ArgumentNullException.ThrowIfNull(intent);
        cancellationToken.ThrowIfCancellationRequested();
        MviConcurrency policy;
        string? group;
        try { (policy, group) = _handler.GetConcurrency(intent); }
        catch
        {
            if (reserved) _executionSlots.Release();
            throw;
        }
        object key = (object?)group ?? intent.GetType();
        lock (_gate)
        {
            if (reserved) _executionSlots.Release();
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (policy == MviConcurrency.Drop && _busy.Contains(key)) return new(MviExecutionResult.Dropped);
            bool queued = policy == MviConcurrency.Sequential && _queues.ContainsKey(key);
            if (queued && _queues[key].Count > _sequentialCapacity) throw new MviCapacityExceededException();
            if (!queued && !_executionSlots.Wait(0, cancellationToken)) throw new MviCapacityExceededException();
            if (policy == MviConcurrency.Drop) _busy.Add(key);
            context ??= new(this, intent.GetType());
            if (policy == MviConcurrency.Sequential)
            {
                if (!queued) _queues[key] = new();
                context.Turn = _queues[key].AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                if (!queued) context.Turn.Value.SetResult();
            }
            if (policy == MviConcurrency.Latest)
            {
                context.Source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                if (_latest.TryGetValue(key, out var previous))
                    previous.Replacement = previous.Source!.CancelAsync();
                _latest[key] = context;
            }
            _active++;
        }
        return ExecuteAsync(intent, cancellationToken, policy, key, context, admitted);
    }
    private async ValueTask<MviExecutionResult> ExecuteAsync(TIntent intent, CancellationToken caller, MviConcurrency policy, object key, Context context, Action? admitted)
    {
        using var scope = Target.Begin();
        try
        {
            admitted?.Invoke();
            if (policy == MviConcurrency.Drop) DropChanged?.Invoke(key);
            using CancellationTokenSource? linked = context.Source is null && caller.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token) : null;
            CancellationToken token = context.Source?.Token ?? linked?.Token ?? _lifetime.Token;
            if (context.Turn is { } turn) await turn.Value.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await _pipeline.InvokeAsync(intent, context, token, context.Failures).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            context.Error = error;
            throw;
        }
        finally
        {
            lock (_gate)
            {
                // 与 Reduce 使用同一把锁，封住处理结束后偷用上下文的竞态。
                context.Closed = true;
                if (context.Source is not null && context.Replacement is null) _latest.Remove(key);
                if (policy == MviConcurrency.Drop) _busy.Remove(key);
                if (context.Turn is { } node)
                {
                    var queue = _queues[key];
                    bool running = node == queue.First;
                    queue.Remove(node);
                    if (queue.First is null)
                    {
                        _queues.Remove(key);
                        _executionSlots.Release();
                    }
                    else if (running) queue.First.Value.SetResult();
                }
                else _executionSlots.Release();
                if (context.Replacement is null) FinishOperation();
            }
            if (policy == MviConcurrency.Drop) DropChanged?.Invoke(key);
            if (context.Replacement is { } cancellation)
            {
                try { await cancellation.ConfigureAwait(false); }
                catch (Exception exception) { ReportError(exception); }
                finally { lock (_gate) FinishOperation(); }
            }
            context.Source?.Dispose();
            if (context.Error is { } error)
            {
                string source = ReferenceEquals(error, context.ReducerError) ? "Reducer" :
                    ReferenceEquals(error, context.Failures.Middleware) ? "Middleware" : "Handler";
                if (Target.Stream is not null) Target.Report(error, source, intent.GetType());
                if (context.Failures.Secondary is { } secondary)
                    foreach (Exception cleanup in secondary) Target.Report(cleanup, "Middleware", intent.GetType(), true);
            }
            if (context.Replacement is not null) throw new OperationCanceledException();
        }
    }

    private void FinishOperation()
    {
        if (--_active == 0 && _stopping) _drained.TrySetResult();
    }
    /// <summary>同步接纳通知；仅保证进入队列，后续失败通过 Errors 报告。</summary>
    /// <param name="intent">通知映射后的本地意图。</param>
    /// <returns>是否进入有界等待队列。</returns>
    public bool TryPost(TIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        lock (_gate) return !_stopping && _notifications.Writer.TryWrite(intent);
    }
    private async Task ProcessNotificationsAsync()
    {
        try
        {
            while (await _notifications.Reader.WaitToReadAsync(_lifetime.Token).ConfigureAwait(false))
            {
                await _executionSlots.WaitAsync(_lifetime.Token).ConfigureAwait(false);
                TIntent intent;
                lock (_gate)
                {
                    if (_stopping || !_notifications.Reader.TryRead(out intent!))
                    {
                        _executionSlots.Release();
                        if (_stopping) return;
                        continue;
                    }
                }
                try { await DispatchCore(intent, default, true).ConfigureAwait(false); }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { break; }
                catch (ObjectDisposedException) when (_lifetime.IsCancellationRequested) { break; }
                catch (Exception exception) { if (Target.Stream is null) Target.Report(exception, "Handler", intent.GetType()); }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
    private bool Commit(Context context, Func<TState, bool>? guard, IMviMutation<TState> mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        bool publish;
        lock (_gate)
        {
            if (guard is not null && (_stopping || context.Closed || context.Replacement is not null)) return false;
            if (context.Replacement is not null) throw new OperationCanceledException();
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (context.Closed) throw new InvalidOperationException("Intent 已结束，不能继续使用它的上下文。");
            if (guard is not null && !guard(_current)) return false;
            TState next;
            try
            {
                next = _reducer.Reduce(_current, mutation);
                ArgumentNullException.ThrowIfNull(next);
            }
            catch (Exception error) { context.ReducerError = error; throw; }
            if (EqualityComparer<TState>.Default.Equals(_current, next)) return true;
            _current = next;
            _publications.Enqueue((next, null));
            publish = !_publishing;
            _publishing = true;
        }
        if (publish) PublishPending();
        return true;
    }
    internal IDisposable SubscribeEffects(Action<object, Type> receive)
    {
        lock (_gate)
        {
            long start = _sequence;
            return _effects.Subscribe(signal =>
            {
                if (signal.Sequence > start) receive(signal.Value, signal.Intent);
            });
        }
    }
    private void PublishPending()
    {
        while (true)
        {
            (TState State, Effect? Signal) next;
            lock (_gate)
            {
                if (_publications.Count == 0) { _publishing = false; return; }
                next = _publications.Dequeue();
            }
            // 订阅者可以派发新 Intent；队列保证重入时仍按提交顺序发布。
            try
            {
                if (next.Signal is { } signal) _effects.OnNext(signal);
                else _states.Value = next.State;
            }
            catch (Exception exception) { ReportError(exception); }
        }
    }
    private void ReportError(Exception exception) => Target.Report(exception, "Store");
    /// <summary>停止准入并请求取消；状态已提交的部分不会回滚。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            _notifications.Writer.TryComplete();
            _cancellation = _lifetime.CancelAsync();
            if (_active == 0) _drained.TrySetResult();
        }
    }
    /// <summary>启动异步回收；需要确认资源已释放的所有者必须等待 DisposeAsync。</summary>
    public void Dispose()
    {
        Stop();
        lock (_gate) _disposeTask ??= Task.Run(ReleaseAsync);
        GC.SuppressFinalize(this);
    }
    /// <summary>等待所有已准入 Handler 退出后释放流；不伪装成强制终止外部任务。</summary>
    /// <returns>真正释放完成的任务。</returns>
    public ValueTask DisposeAsync()
    {
        Dispose();
        lock (_gate) return new(_disposeTask!);
    }
    private async Task ReleaseAsync()
    {
        try { await _cancellation!.ConfigureAwait(false); }
        catch (Exception exception) { ReportError(exception); }
        await _notificationWorker.ConfigureAwait(false);
        await _drained.Task.ConfigureAwait(false);
        while (_notifications.Reader.TryRead(out _)) { }
        _effects.Dispose(); _states.Dispose(); _lifetime.Dispose(); _executionSlots.Dispose();
    }
    internal sealed class RequestContext<TResponse>(MviStore<TState, TIntent> owner, Type intentType) : Context(owner, intentType)
    {
        private TResponse _response = default!;
        private bool _answered;
        internal TResponse Response
        {
            get => _answered ? _response : throw new InvalidOperationException("请求处理器未提供响应。");
            set { _response = value; _answered = true; }
        }
    }

    internal class Context(MviStore<TState, TIntent> owner, Type intentType) : IIntentContext<TState>
    {
        internal readonly MviMiddlewarePipeline<TState, TIntent>.Failures Failures = new();
        internal Exception? Error;
        internal Exception? ReducerError;
        internal bool Closed;
        internal CancellationTokenSource? Source;
        internal Task? Replacement;
        internal LinkedListNode<TaskCompletionSource>? Turn;
        public TState State { get { lock (owner._gate) { if (Closed) throw new InvalidOperationException("Intent 已结束。"); return owner._current; } } }
        public void Reduce(IMviMutation<TState> mutation) => owner.Commit(this, null, mutation);
        public void Emit(object effect)
        {
            ArgumentNullException.ThrowIfNull(effect);
            lock (owner._gate)
            {
                if (Closed) throw new InvalidOperationException("Intent 已结束。");
                if (owner._stopping || Replacement is not null) return;
                owner._publications.Enqueue((owner._current, new(++owner._sequence, effect, intentType)));
                if (owner._publishing) return;
                owner._publishing = true;
            }
            owner.PublishPending();
        }
        public bool TryReduce(Func<TState, bool> guard, IMviMutation<TState> mutation)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return owner.Commit(this, guard, mutation);
        }
    }
}
