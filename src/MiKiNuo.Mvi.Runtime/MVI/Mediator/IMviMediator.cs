namespace MiKiNuo.Mvi.Runtime.MVI.Mediator;

using MiKiNuo.Mvi.Abstractions.MVI.Mediator;

/// <summary>
/// 表示真正的 Request/Response 中介者，并支持发布通知事实。
/// </summary>
public interface IMviMediator
{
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
