using MiKiNuo.Mvi.Abstractions.MVI.Intent;
using MiKiNuo.Mvi.Abstractions.MVI.State;
namespace MiKiNuo.Mvi.Runtime.MVI.Intent;
/// <summary>生成式业务 Handler 的可选基类，同时提供本组件的通信入口。</summary>
/// <typeparam name="TState">组件状态。</typeparam>
/// <typeparam name="TIntent">组件意图。</typeparam>
public abstract class MviIntentHandler<TState, TIntent>
    : IIntentHandler<TIntent, TState>, IMviIntentSinkAttachable<TIntent>
    where TState : IMviState where TIntent : IMviIntent
{
    private IMviIntentSink<TIntent>? _sink;
    /// <inheritdoc/>
    public virtual (MviConcurrency Policy, string? Group) GetConcurrency(TIntent intent) => GetConcurrency(intent.GetType());
    /// <inheritdoc/>
    public virtual (MviConcurrency Policy, string? Group) GetConcurrency(Type intentType) => default;
    /// <summary>由生成器实现类型化方法分派。</summary>
    /// <param name="intent">用户意图。</param>
    /// <param name="context">状态变化上下文。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>业务处理任务。</returns>
    public abstract ValueTask HandleAsync(TIntent intent, IIntentContext<TState> context, CancellationToken cancellationToken);
    /// <summary>只允许接到一个 Store，避免同一个 Handler 被不同组件借用。</summary>
    /// <param name="sink">所属 Store。</param>
    public void Attach(IMviIntentSink<TIntent> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (Interlocked.CompareExchange(ref _sink, sink, null) is not null)
            throw new InvalidOperationException("Handler 已绑定到 Store，不能复用。");
    }
    /// <summary>供公开路由把外部请求转换为本组件意图；不是跨组件 Store 访问。</summary>
    /// <param name="intent">本地意图。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>本地业务处理任务。</returns>
    protected ValueTask<MviExecutionResult> DispatchIntentAsync(TIntent intent, CancellationToken cancellationToken = default)
        => (_sink ?? throw new InvalidOperationException("Handler 尚未绑定 Store。")).DispatchAsync(intent, cancellationToken);
    /// <summary>供同步通知入口进行有界接纳。</summary>
    /// <param name="intent">本地意图。</param>
    /// <returns>是否接纳。</returns>
    protected bool TryAcceptIntent(TIntent intent) => _sink?.TryPost(intent) == true;

    /// <summary>只等待通知进入组件的有界队列。</summary>
    /// <param name="notification">已发生的事实。</param>
    public void AcceptNotification(Abstractions.MVI.Mediator.IMviNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (!TryAcceptIntent((TIntent)notification)) throw new InvalidOperationException("组件已关闭或通知队列已满。");
    }

    /// <summary>经所属组件的执行管线取得本次请求的响应。</summary>
    /// <typeparam name="TResponse">请求声明的响应类型。</typeparam>
    /// <param name="request">本次请求。</param>
    /// <param name="token">取消标记。</param>
    /// <returns>处理器返回的业务响应。</returns>
    public ValueTask<TResponse> DispatchRequestAsync<TResponse>(Abstractions.MVI.Mediator.IMviRequest<TResponse> request, CancellationToken token)
        => (_sink as Store.MviStore<TState, TIntent> ?? throw new InvalidOperationException("Handler 尚未绑定 Store。"))
            .RequestAsync<TResponse>((TIntent)request, token);

    /// <summary>将响应写入当前调用独占的上下文。</summary>
    /// <typeparam name="TResponse">业务响应类型。</typeparam>
    /// <param name="context">当前调用上下文。</param>
    /// <param name="response">处理器返回的响应任务。</param>
    /// <returns>响应写入任务。</returns>
    protected static async ValueTask ReplyAsync<TResponse>(IIntentContext<TState> context, ValueTask<TResponse> response)
    {
        ArgumentNullException.ThrowIfNull(context);
        var result = await response.ConfigureAwait(false);
        if (context is Store.MviStore<TState, TIntent>.RequestContext<TResponse> request) request.Response = result;
    }
}
