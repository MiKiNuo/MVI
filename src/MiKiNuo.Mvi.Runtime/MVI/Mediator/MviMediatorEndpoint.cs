namespace MiKiNuo.Mvi.Runtime.MVI.Mediator;

using MiKiNuo.Mvi.Abstractions.MVI.Mediator;
using MiKiNuo.Mvi.Runtime.MVI.Composition;

/// <summary>绑定来源实例与组合范围的通信端点。</summary>
public sealed class MviMediatorEndpoint : IMviMediator, IDisposable
{
    /// <summary>所属组合范围。</summary>
    private readonly MviCompositionScope _scope;
    internal CancellationTokenSource Lifetime { get; } = new();
    internal MviFeatureInstance? Owner { get; set; }
    internal bool RequiresParent { get; init; }
    internal bool IsAvailable => Owner?.IsAvailable ?? !RequiresParent;
    private readonly object _requestGate = new();
    private int _activeRequests;
    private TaskCompletionSource? _requestsDrained;

    /// <summary>初始化实例端点。</summary>
    /// <param name="scope">所属范围。</param>
    /// <param name="instanceId">实例标识。</param>
    internal MviMediatorEndpoint(MviCompositionScope scope, Guid instanceId)
    {
        _scope = scope;
        InstanceId = instanceId;
    }

    /// <summary>获取实例标识。</summary>
    public Guid InstanceId { get; }

    /// <summary>把端点交给同一标识的 Feature；关闭时撤销接线并等待目标请求退出。</summary>
    /// <param name="instance">拥有该端点与处理器依赖的实例。</param>
    public void AttachTo(MviFeatureInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Id != InstanceId) throw new ArgumentException("端点和 Feature 的实例标识必须一致。", nameof(instance));
        _scope.AttachOwner(instance);
    }

    internal void BeginRequest()
    {
        ObjectDisposedException.ThrowIf(Owner?.IsClosed == true, this);
        lock (_requestGate) _activeRequests++;
    }

    internal void EndRequest()
    {
        lock (_requestGate)
        {
            if (--_activeRequests == 0) _requestsDrained?.TrySetResult();
        }
    }

    internal Task WaitForRequestsAsync()
    {
        // Feature 撤销接线后才等待；计数包含接管端点前已经准入的请求。
        lock (_requestGate) return _activeRequests == 0 ? Task.CompletedTask
            : (_requestsDrained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    /// <summary>向绑定目标发送请求。</summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="request">请求契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>处理器返回的业务响应。</returns>
    public ValueTask<TResponse> SendAsync<TResponse>(IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
        => _scope.SendAsync(InstanceId, request, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<TResponse> SendToAsync<TResponse>(Guid instanceId, IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
        => _scope.SendAsync(InstanceId, request, cancellationToken, instanceId);

    /// <inheritdoc/>
    public ValueTask<TResponse> SendToAsync<TResponse>(string componentKey, IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(componentKey);
        return _scope.SendAsync(InstanceId, request, cancellationToken, componentKey: componentKey);
    }

    /// <inheritdoc/>
    public async ValueTask<TResponse> SendAcrossAsync<TResponse>(IMviMediator target, IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        if (target is not MviMediatorEndpoint destination) throw new ArgumentException("需要目标组件端点。", nameof(target));
        ObjectDisposedException.ThrowIf(!IsAvailable, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token, cancellationToken);
        return await destination.SendToAsync(destination.InstanceId, request, linked.Token).ConfigureAwait(false);
    }

    /// <summary>发布事实并返回同步接纳明细，不等待后续副作用。</summary>
    /// <typeparam name="TNotification">通知类型。</typeparam>
    /// <param name="notification">通知契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>快照内所有订阅的投递报告。</returns>
    public ValueTask<MviNotificationReport> PublishAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : IMviNotification
        => _scope.PublishAsync(InstanceId, notification, cancellationToken);

    /// <summary>注销实例端点。</summary>
    public void Dispose() => _scope.Remove(InstanceId);
}
