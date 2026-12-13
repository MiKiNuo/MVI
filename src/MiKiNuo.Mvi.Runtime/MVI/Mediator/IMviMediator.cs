namespace MiKiNuo.Mvi.Runtime.MVI.Mediator;

using MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>
/// 表示真正的 Request/Response 中介者，并支持发布通知事实。
/// </summary>
public interface IMviMediator
{
    /// <summary>按业务键查找工作区内唯一匹配的接收方。</summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="componentKey">目标业务键。</param>
    /// <param name="request">请求契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>目标实例的响应。</returns>
    public ValueTask<TResponse> SendToAsync<TResponse>(string componentKey, IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("此中介者不支持业务键路由。");

    /// <summary>显式使用另一工作区提供的目标端点，不按全局标识查找。</summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="target">目标组件的中介者。</param>
    /// <param name="request">请求契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>目标实例的响应。</returns>
    public ValueTask<TResponse> SendAcrossAsync<TResponse>(IMviMediator target, IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("此中介者不支持跨工作区路由。");

    /// <summary>仅向本工作区指定实例发送请求。</summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="instanceId">目标实例标识。</param>
    /// <param name="request">请求契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>目标返回的响应。</returns>
    public ValueTask<TResponse> SendToAsync<TResponse>(Guid instanceId, IMviRequest<TResponse> request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("此中介者不支持实例路由。");

    /// <summary>
    /// 发送请求并返回响应。
    /// </summary>
    /// <typeparam name="TResponse">响应类型。</typeparam>
    /// <param name="request">请求对象。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>响应对象。</returns>
    public ValueTask<TResponse> SendAsync<TResponse>(
        IMviRequest<TResponse> request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 发布事实并返回同步接纳明细，不等待后续副作用。
    /// </summary>
    /// <typeparam name="TNotification">通知类型。</typeparam>
    /// <param name="notification">通知契约。</param>
    /// <param name="cancellationToken">取消标记。</param>
    /// <returns>快照内所有订阅的投递报告。</returns>
    public ValueTask<MviNotificationReport> PublishAsync<TNotification>(
        TNotification notification,
        CancellationToken cancellationToken = default)
        where TNotification : IMviNotification;
}
