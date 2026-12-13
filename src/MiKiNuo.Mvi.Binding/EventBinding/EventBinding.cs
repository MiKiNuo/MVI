using MiKiNuo.Mvi.Runtime.MVI.Store;
using MiKiNuo.Mvi.Abstractions.MVI.Intent;

namespace MiKiNuo.Mvi.Binding.EventBinding;

/// <summary>
/// 表示事件源接口，封装平台原生事件并提供统一的订阅能力。
/// </summary>
/// <typeparam name="TEvent">事件数据类型。</typeparam>
/// <remarks>
/// 每个平台（Avalonia / Godot）实现自己的 <see cref="IEventSource{TEvent}"/> 适配器，
/// 把原生事件转换为统一的订阅模型。
/// </remarks>
public interface IEventSource<TEvent>
{
    /// <summary>
    /// 订阅事件源。
    /// </summary>
    /// <param name="handler">事件处理器。</param>
    /// <returns>用于取消订阅的可释放资源。</returns>
    public IDisposable Subscribe(Action<TEvent> handler);
}

/// <summary>
/// 表示事件绑定接口，把事件源 + Intent 映射器组合为可附加到组件的绑定。
/// </summary>
public interface IEventBinding
{
    /// <summary>
    /// 附加绑定到 Intent 派发器。
    /// </summary>
    /// <param name="dispatcher">Intent 派发器。</param>
    /// <returns>用于取消绑定的可释放资源。</returns>
    public IDisposable Attach(IMviIntentDispatcher dispatcher);
}

/// <summary>
/// 表示泛型事件绑定实现，把事件源 + Intent 映射器组合为事件绑定。
/// </summary>
/// <typeparam name="TEvent">事件数据类型。</typeparam>
public sealed class EventBinding<TEvent> : IEventBinding
{
    private readonly IEventSource<TEvent> _source;
    private readonly Func<TEvent, IMviIntent> _mapper;

    /// <summary>
    /// 初始化事件绑定。
    /// </summary>
    /// <param name="source">事件源。</param>
    /// <param name="mapper">事件到 Intent 的映射器。</param>
    public EventBinding(IEventSource<TEvent> source, Func<TEvent, IMviIntent> mapper)
    {
        _source = source;
        _mapper = mapper;
    }

    /// <summary>
    /// 附加绑定到 Intent 派发器并返回可释放资源。
    /// </summary>
    /// <param name="dispatcher">Intent 派发器。</param>
    /// <returns>用于取消绑定的可释放资源。</returns>
    public IDisposable Attach(IMviIntentDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return _source.Subscribe(value => _ = DispatchAsync(dispatcher, value));
    }

    private async Task DispatchAsync(IMviIntentDispatcher dispatcher, TEvent value)
    {
        ErrorTarget target = dispatcher is MviComponent component ? component.Target : default;
        using var scope = target.Begin();
        try { await dispatcher.DispatchAsync(_mapper(value)).ConfigureAwait(false); }
        catch (Exception error) { target.Report(error, "Binding"); }
    }
}

/// <summary>
/// 表示 MVI 组件基类，提供 Intent 派发入口并管理组件生命周期。
/// </summary>
/// <remarks>
/// ViewModel 基类继承本类，通过 <see cref="GetIntentDispatcher"/> 暴露派发入口；
/// View 层创建 <see cref="EventBinding{TEvent}"/> 后调用
/// <see cref="EventBinding{TEvent}.Attach"/> 注册到 View 侧的 <c>MviDisposableBag</c>，
/// 实现"事件订阅生命周期随 View 重新绑定自动回收"。
/// </remarks>
public abstract class MviComponent : IDisposable, IMviIntentDispatcher
{
    private bool _isDisposed;

    internal ErrorTarget Target { get; set; }

    /// <summary>借用调用方的错误流。</summary>
    /// <param name="errorStream">共享错误流。</param>
    protected MviComponent(MviErrorStream? errorStream = null) => Target = new(errorStream, GetType());

    /// <summary>
    /// 显式实现 <see cref="IMviIntentDispatcher.DispatchAsync"/>。
    /// </summary>
    /// <param name="intent">意图。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>表示异步派发过程的任务。</returns>
    ValueTask<MviExecutionResult> IMviIntentDispatcher.DispatchAsync(
        IMviIntent intent,
        CancellationToken cancellationToken)
    {
        return DispatchIntentAsync(intent, cancellationToken);
    }

    /// <summary>
    /// 获取 Intent 派发器，供 View 层把事件绑定映射为 Intent 派发。
    /// </summary>
    /// <returns>当前组件的 Intent 派发器。</returns>
    public IMviIntentDispatcher GetIntentDispatcher() => this;

    /// <summary>
    /// 派发 Intent 到 Store 的核心实现。
    /// </summary>
    /// <param name="intent">意图。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>表示异步派发过程的任务。</returns>
    protected abstract ValueTask<MviExecutionResult> DispatchCoreAsync(
        IMviIntent intent,
        CancellationToken cancellationToken);

    /// <summary>
    /// 派发 Intent，并统一报告失败。
    /// </summary>
    /// <param name="intent">意图。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>表示异步派发过程的任务。</returns>
    protected async ValueTask<MviExecutionResult> DispatchIntentAsync(
        IMviIntent intent,
        CancellationToken cancellationToken = default)
    {
        using var scope = Target.Begin();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(intent);

        try
        {
            return await DispatchCoreAsync(intent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (Target.Stream is not null) Target.Report(exception, "Binding", intent.GetType());
            throw;
        }
    }

    /// <summary>
    /// 为同步 UI adapter 启动派发，并确保失败已被观察。
    /// </summary>
    /// <param name="intent">意图。</param>
    protected void QueueDispatch(IMviIntent intent)
    {
        ValueTask<MviExecutionResult> dispatch = DispatchIntentAsync(intent);
        if (!dispatch.IsCompletedSuccessfully)
        {
            _ = IgnoreReportedFailureAsync(dispatch);
        }
    }

    private async Task IgnoreReportedFailureAsync(ValueTask<MviExecutionResult> dispatch)
    {
        try
        {
            await dispatch.ConfigureAwait(false);
        }
        catch (Exception error) { if (Target.Stream is null) Target.Report(error, "Binding"); }
    }

    /// <summary>
    /// 释放组件资源。
    /// </summary>
    public virtual void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// 表示基于委托的事件源适配器，把任意订阅逻辑封装为事件源。
/// </summary>
/// <typeparam name="TEvent">事件数据类型。</typeparam>
public sealed class DelegateEventSource<TEvent> : IEventSource<TEvent>
{
    private readonly Func<Action<TEvent>, IDisposable> _subscribeFunc;

    /// <summary>
    /// 初始化委托事件源。
    /// </summary>
    /// <param name="subscribeFunc">订阅函数。</param>
    public DelegateEventSource(Func<Action<TEvent>, IDisposable> subscribeFunc)
    {
        _subscribeFunc = subscribeFunc;
    }

    /// <summary>
    /// 订阅事件源并返回可释放资源。
    /// </summary>
    /// <param name="handler">事件处理器。</param>
    /// <returns>用于取消订阅的可释放资源。</returns>
    public IDisposable Subscribe(Action<TEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return _subscribeFunc(handler);
    }
}

/// <summary>
/// 表示基于一次性清理动作的可释放资源实现。
/// </summary>
public sealed class ActionDisposable : IDisposable
{
    private Action? _disposeAction;

    /// <summary>
    /// 初始化可释放资源。
    /// </summary>
    /// <param name="disposeAction">清理动作。</param>
    public ActionDisposable(Action disposeAction)
    {
        _disposeAction = disposeAction;
    }

    /// <summary>
    /// 执行一次性清理动作。
    /// </summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposeAction, null)?.Invoke();
    }
}
